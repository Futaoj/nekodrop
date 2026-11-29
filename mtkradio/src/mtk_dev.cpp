// SPDX-License-Identifier: GPL-2.0-only
#include "mtk_dev.h"
#include "mtk_internal.h"
#include "mtk_platform.h"

#include <algorithm>
#include <cstring>

namespace mtk {
std::string hex32(uint32_t v) {
  char buf[16];
  std::snprintf(buf, sizeof(buf), "0x%08x", v);
  return buf;
}

MtkDevice::~MtkDevice() { close(); }

void MtkDevice::log(const std::string &msg) {
  if (_log) _log(msg);
}

/* --------------------------------------------------------------------------
 * Register Address Translation & Access
 * -------------------------------------------------------------------------- */
uint32_t MtkDevice::remap_l1(uint32_t addr) {
  if (is_mt7925()) return mt7925_remap_l1(addr);
  const uint32_t offset = addr & MT_HIF_REMAP_L1_OFFSET;
  const uint32_t base = (addr >> 16) & 0xffffu;
  if (_l1_base != base) {
    uint32_t cur = _proxy.read32(MT_HIF_REMAP_L1);
    cur = (cur & ~MT_HIF_REMAP_L1_MASK) | field_prep(MT_HIF_REMAP_L1_MASK, base);
    _proxy.write32(MT_HIF_REMAP_L1, cur);
    (void)_proxy.read32(MT_HIF_REMAP_L1); /* flush posted write */
    _l1_base = base;
  }
  return MT_HIF_REMAP_BASE_L1 + offset;
}

uint32_t MtkDevice::translate_addr(uint32_t addr) {
  if (is_mt7925()) return mt7925_translate_addr(addr);
  if (addr < 0x100000u) return addr;
  for (const auto &e : kFixedRegMap) {
    if (addr >= e.phys && (addr - e.phys) < e.size) {
      return e.maps + (addr - e.phys);
    }
  }
  if ((addr >= 0x18000000u && addr < 0x18c00000u) ||
      (addr >= 0x70000000u && addr < 0x78000000u) ||
      (addr >= 0x7c000000u && addr < 0x7c400000u)) {
    return remap_l1(addr);
  }
  log("WARNING: unmapped register address " + hex32(addr));
  return 0;
}

uint32_t MtkDevice::rr(uint32_t addr) {
  return _proxy.read32(translate_addr(addr));
}

void MtkDevice::wr(uint32_t addr, uint32_t val) {
  _proxy.write32(translate_addr(addr), val);
}

void MtkDevice::rmw(uint32_t addr, uint32_t mask, uint32_t val) {
  const uint32_t off = translate_addr(addr);
  uint32_t cur = _proxy.read32(off);
  cur = (cur & ~mask) | val;
  _proxy.write32(off, cur);
}

uint32_t MtkDevice::l1_rr(uint32_t addr) {
  return _proxy.read32(remap_l1(addr));
}

void MtkDevice::l1_wr(uint32_t addr, uint32_t val) {
  _proxy.write32(remap_l1(addr), val);
}

bool MtkDevice::poll_reg(uint32_t addr, uint32_t mask, uint32_t want, unsigned timeout_ms) {
  const uint64_t deadline = plat::now_ms() + timeout_ms;
  for (;;) {
    const uint32_t v = rr(addr);
    if (v != 0xdeadfeedu && v != 0xffffffffu && (v & mask) == want) return true;
    if (plat::now_ms() >= deadline) return false;
    plat::sleep_ms(1);
  }
}

/* --------------------------------------------------------------------------
 * Probe & Power Management
 * -------------------------------------------------------------------------- */
bool MtkDevice::driver_own(std::string &error) {
  /* If already driver-owned (OWN_SYNC == 0 and WFSYS_RST valid), do NOT write CLR_OWN again:
   * writing redundant CLR_OWN while in ROM mode can desync the ROM's LPCTL state machine. */
  {
    const uint32_t lpctl = rr(MT_CONN_ON_LPCTL);
    const uint32_t rst = rr(MT_WFSYS_SW_RST_B);
    if (lpctl != 0xdeadfeedu && (lpctl & PCIE_LPCR_HOST_OWN_SYNC) == 0 &&
        rst != 0xdeadfeedu && rst != 0xffffffffu) {
      return true;
    }
  }

  const uint64_t deadline = plat::now_ms() + 500;
  for (;;) {
    wr(MT_CONN_ON_LPCTL, PCIE_LPCR_HOST_CLR_OWN);

    for (int i = 0; i < 50; i++) {
      const uint32_t lpctl = rr(MT_CONN_ON_LPCTL);
      const uint32_t rst = rr(MT_WFSYS_SW_RST_B);
      if (lpctl != 0xdeadfeedu && (lpctl & PCIE_LPCR_HOST_OWN_SYNC) == 0 &&
          rst != 0xdeadfeedu && rst != 0xffffffffu) {
        return true;
      }
      if (plat::now_ms() >= deadline) {
        error = "timeout waiting for driver own (LPCTL=" + hex32(lpctl) +
                " WFSYS_RST=" + hex32(rst) + ")";
        return false;
      }
      plat::sleep_ms(1);
    }
  }
}

bool MtkDevice::wfsys_reset(std::string &error) {
  /* Exact match to upstream mt792x_wfsys_reset_default():
   * toggle WFSYS_SW_RST_B and wait for WFSYS_SW_INIT_DONE + 50 ms ROM boot.
   * Do NOT write SET_OWN or redundant CLR_OWN, and do NOT poll MISC==1 (it stays 0 until FW). */
  clear(MT_WFSYS_SW_RST_B, WFSYS_SW_RST_B);
  plat::sleep_ms(50);
  set(MT_WFSYS_SW_RST_B, WFSYS_SW_RST_B);
  if (!poll_reg(MT_WFSYS_SW_RST_B, WFSYS_SW_INIT_DONE, WFSYS_SW_INIT_DONE, 500)) {
    error = "timeout waiting for WFSYS_SW_INIT_DONE (RST=" + hex32(rr(MT_WFSYS_SW_RST_B)) + ")";
    return false;
  }
  plat::sleep_ms(50);
  return true;
}

bool MtkDevice::probe(std::string &error, const std::wstring &instance_id) {
  if (_probe_complete) return true;
  if (!_proxy.is_open()) {
    if (!_proxy.open(error, instance_id)) return false;
  }

  log("regproxy opened: PCI " + hex32((_proxy.vendor() << 16) | _proxy.device()) +
      " BAR0=" + hex32(_proxy.bar_len()));

  if (_proxy.vendor() != PCI_VENDOR_MEDIATEK && _proxy.vendor() != 0x0b48) {
    error = "bound card is not MediaTek (vendor=" + hex32(_proxy.vendor()) + ")";
    return false;
  }
  if (_proxy.vendor() == PCI_VENDOR_MEDIATEK && _proxy.device() == 0x7925u) {
    if (instance_id.empty()) {
      error = "MT7925 requires the dedicated E138 radio and an exact PCI instance ID";
      return false;
    }
    _probe_complete = mt7925_probe(error);
    return _probe_complete;
  }

  if (_proxy.bar_len() < 0x100000u) {
    error = "BAR0 too small for MT7921/MT7922 (" + hex32(_proxy.bar_len()) + ", need >= 1 MiB)";
    return false;
  }

  /* Take driver ownership before reading chip ID registers. */
  if (!driver_own(error)) return false;

  _chip_id = l1_rr(MT_HW_CHIPID) & 0xffffu;
  _hw_rev = l1_rr(MT_HW_REV) & 0xffu;
  const uint32_t pcie_cmd = _proxy.read32(0x11004);
  const uint32_t pcie_pm = _proxy.read32(MT_PCIE_MAC_PM);
  log("MTK chip_id=" + hex32(_chip_id) + " hw_rev=" + hex32(_hw_rev) +
      " pcie_cfg_cmd=" + hex32(pcie_cmd) + " pcie_pm=" + hex32(pcie_pm));

  if (_chip_id != 0x7922 && _chip_id != 0x7961 && _chip_id != 0x7920) {
    error = "unexpected MediaTek chip_id " + hex32(_chip_id);
    return false;
  }
  _probe_complete = true;
  return true;
}

/* --------------------------------------------------------------------------
 * WFDMA Ring Setup & Polling
 * -------------------------------------------------------------------------- */
bool MtkDevice::dma_disable(bool force, std::string &error) {
  clear(MT_WFDMA0_GLO_CFG, MT_WFDMA0_GLO_CFG_TX_DMA_EN | MT_WFDMA0_GLO_CFG_RX_DMA_EN |
                               MT_WFDMA0_GLO_CFG_CSR_DISP_BASE_PTR_CHAIN_EN |
                               MT_WFDMA0_GLO_CFG_OMIT_TX_INFO | MT_WFDMA0_GLO_CFG_OMIT_RX_INFO |
                               MT_WFDMA0_GLO_CFG_OMIT_RX_INFO_PFET2);
  if (!poll_reg(MT_WFDMA0_GLO_CFG,
                MT_WFDMA0_GLO_CFG_TX_DMA_BUSY | MT_WFDMA0_GLO_CFG_RX_DMA_BUSY, 0, 500)) {
    error = "WFDMA failed to go idle";
    return false;
  }

  /* Disable interrupts (we poll in user mode). */
  wr(MT_WFDMA0_HOST_INT_ENA, 0);
  wr(MT_PCIE_MAC_INT_ENABLE, 0);

  if (force) {
    clear(MT_WFDMA0_RST, MT_WFDMA0_RST_DMASHDL_ALL_RST | MT_WFDMA0_RST_LOGIC_RST);
    set(MT_WFDMA0_RST, MT_WFDMA0_RST_DMASHDL_ALL_RST | MT_WFDMA0_RST_LOGIC_RST);
  }
  _dma_running = false;
  _tx_pending_kick = false;
  return true;
}

bool MtkDevice::alloc_tx_ring(Ring &r, uint32_t reg_base, uint32_t count, bool with_txwi,
                              std::string &error) {
  r.reg_base = reg_base;
  r.count = count;
  r.head = 0;
  r.tail = 0;
  r.rx_reasm.clear();
  r.rx_reasm_drop = false;
  r.desc_buf = _dma.alloc(count * sizeof(MtkDesc), 256);
  if (!r.desc_buf) {
    error = "failed to allocate 32-bit DMA descriptors for TX ring";
    return false;
  }
  r.bufs.resize(count);
  if (with_txwi) r.txwi.resize(count);
  MtkDesc *d = r.descs();
  for (uint32_t i = 0; i < count; i++) {
    r.bufs[i] = _dma.alloc_page();
    if (!r.bufs[i]) {
      error = "failed to allocate 32-bit DMA TX payload page";
      return false;
    }
    if (with_txwi) {
      r.txwi[i] = _dma.alloc(MT_TXD_SIZE + sizeof(MtkHwTxp), 64);
      if (!r.txwi[i]) {
        error = "failed to allocate 32-bit DMA TXWI buffer";
        return false;
      }
    }
    d[i].buf0 = 0;
    d[i].ctrl = MT_DMA_CTL_DMA_DONE;
    d[i].buf1 = 0;
    d[i].info = 0;
  }
  if (!is_mt7925()) program_ring(r, false);
  return true;
}

bool MtkDevice::alloc_rx_ring(Ring &r, uint32_t reg_base, uint32_t count, std::string &error) {
  r.reg_base = reg_base;
  r.count = count;
  r.head = 0;
  r.tail = 0;
  r.rx_reasm.clear();
  r.rx_reasm_drop = false;
  r.rx_didx = {};
  r.desc_buf = _dma.alloc(count * sizeof(MtkDesc), 256);
  if (!r.desc_buf) {
    error = "failed to allocate 32-bit DMA descriptors for RX ring";
    return false;
  }
  r.bufs.resize(count);
  MtkDesc *d = r.descs();
  for (uint32_t i = 0; i < count; i++) {
    r.bufs[i] = _dma.alloc_page();
    if (!r.bufs[i]) {
      error = "failed to allocate 32-bit DMA RX buffer page";
      return false;
    }
    d[i].buf0 = r.bufs[i].pa;
    d[i].ctrl = field_prep(MT_DMA_CTL_SD_LEN0, static_cast<uint32_t>(DmaPool32::kPageBytes));
    d[i].buf1 = 0;
    d[i].info = 0;
  }
  /* Arm all descriptors except one so cpu_idx = count - 1. */
  r.head = count - 1;
  if (!is_mt7925()) program_ring(r, true);
  return true;
}

void MtkDevice::program_ring(const Ring &r, bool is_rx) {
  (void)is_rx;
  wr(r.reg_base + 0x0, r.desc_buf.pa);
  wr(r.reg_base + 0x4, r.count);
  wr(r.reg_base + 0x8, 0);
  wr(r.reg_base + 0xc, 0);
}

bool MtkDevice::dma_enable(std::string &error) {
  /* Prefetch settings for MT7921/MT7922 (mt792x_dma.c lines 265-279) */
  wr(MT_WFDMA0_RX_RING0_EXT_CTRL, prefetch_val(0x000, 0x4));
  wr(MT_WFDMA0_RX_RING2_EXT_CTRL, prefetch_val(0x040, 0x4));
  wr(MT_WFDMA0_RX_RING3_EXT_CTRL, prefetch_val(0x080, 0x4));
  wr(MT_WFDMA0_RX_RING4_EXT_CTRL, prefetch_val(0x0c0, 0x4));
  wr(MT_WFDMA0_RX_RING5_EXT_CTRL, prefetch_val(0x100, 0x4));

  wr(MT_WFDMA0_TX_RING0_EXT_CTRL, prefetch_val(0x140, 0x4));
  wr(MT_WFDMA0_TX_RING1_EXT_CTRL, prefetch_val(0x180, 0x4));
  wr(MT_WFDMA0_TX_RING2_EXT_CTRL, prefetch_val(0x1c0, 0x4));
  wr(MT_WFDMA0_TX_RING3_EXT_CTRL, prefetch_val(0x200, 0x4));
  wr(MT_WFDMA0_TX_RING4_EXT_CTRL, prefetch_val(0x240, 0x4));
  wr(MT_WFDMA0_TX_RING5_EXT_CTRL, prefetch_val(0x280, 0x4));
  wr(MT_WFDMA0_TX_RING6_EXT_CTRL, prefetch_val(0x2c0, 0x4));
  wr(MT_WFDMA0_TX_RING16_EXT_CTRL, prefetch_val(0x340, 0x4));
  wr(MT_WFDMA0_TX_RING17_EXT_CTRL, prefetch_val(0x380, 0x4));

  wr(MT_WFDMA0_RST_DTX_PTR, ~0u);
  wr(MT_WFDMA0_PRI_DLY_INT_CFG0, 0);

  set(MT_WFDMA0_GLO_CFG,
      MT_WFDMA0_GLO_CFG_TX_WB_DDONE | MT_WFDMA0_GLO_CFG_FIFO_LITTLE_ENDIAN |
          MT_WFDMA0_GLO_CFG_CLK_GAT_DIS | MT_WFDMA0_GLO_CFG_OMIT_TX_INFO |
          field_prep(MT_WFDMA0_GLO_CFG_DMA_SIZE, 3) | MT_WFDMA0_GLO_CFG_FIFO_DIS_CHECK |
          MT_WFDMA0_GLO_CFG_RX_WB_DDONE | MT_WFDMA0_GLO_CFG_CSR_DISP_BASE_PTR_CHAIN_EN |
          MT_WFDMA0_GLO_CFG_OMIT_RX_INFO_PFET2);

  set(MT_WFDMA0_GLO_CFG, MT_WFDMA0_GLO_CFG_TX_DMA_EN | MT_WFDMA0_GLO_CFG_RX_DMA_EN);
  set(MT_WFDMA_DUMMY_CR, MT_WFDMA_NEED_REINIT);

  /* Kick RX rings after WFDMA pointer reset and global enable. */
  wr(_rx_mcu.reg_base + 0x8, _rx_mcu.count - 1);
  wr(_rx_mcu_wa.reg_base + 0x8, _rx_mcu_wa.count - 1);
  wr(_rx_data.reg_base + 0x8, _rx_data.count - 1);

  /* Enable WFDMA0 & PCIE MAC interrupt status masks (matches mt792x_dma_enable). */
  wr(MT_WFDMA0_HOST_INT_STA, ~0u);
  wr(MT_WFDMA0_HOST_INT_ENA, 0x2847fff5u);
  wr(MT_PCIE_MAC_INT_ENABLE, 0xffu);

  _dma_running = true;
  (void)error;
  return true;
}

bool MtkDevice::dma_init(std::string &error) {
  /* Need ~1065 4 KiB pages (< 5 MiB) below 4 GiB for 512-entry RX data + 256-entry TX + MCU rings. */
  if (!_dma.init(2048, 1250, error)) return false;
  log("32-bit DMA pool locked " + std::to_string(_dma.pages_locked()) + " pages (< 4 GiB)");

  /* Register crash-safe close-ops so RegProxy immediately disables interrupts,
   * stops WFDMA, holds WFDMA logic in reset, and holds WFSYS in reset if this
   * process crashes or is forcefully killed before close() runs (#72).
   * Normal close() clears these ops after completing a clean wfsys_reset(). */
  const uint32_t glo_off = translate_addr(MT_WFDMA0_GLO_CFG);
  const uint32_t int_off = translate_addr(MT_WFDMA0_HOST_INT_ENA);
  const uint32_t pcie_int_off = translate_addr(MT_PCIE_MAC_INT_ENABLE);
  const uint32_t rst_off = translate_addr(MT_WFDMA0_RST);
  const uint32_t l1_cur = _proxy.read32(MT_HIF_REMAP_L1);
  const uint32_t l1_wfsys =
      (l1_cur & ~MT_HIF_REMAP_L1_MASK) |
      field_prep(MT_HIF_REMAP_L1_MASK, (MT_WFSYS_SW_RST_B >> 16) & 0xffffu);
  const uint32_t wfsys_off =
      MT_HIF_REMAP_BASE_L1 + (MT_WFSYS_SW_RST_B & MT_HIF_REMAP_L1_OFFSET);
  std::vector<RegOp> close_ops = {
      {int_off, 0, 1},      /* write 0 to WFDMA0 HOST_INT_ENA */
      {pcie_int_off, 0, 1}, /* write 0 to PCIE_MAC_INT_ENABLE */
      {glo_off,
       MT_WFDMA0_GLO_CFG_TX_DMA_EN | MT_WFDMA0_GLO_CFG_RX_DMA_EN |
           MT_WFDMA0_GLO_CFG_CSR_DISP_BASE_PTR_CHAIN_EN | MT_WFDMA0_GLO_CFG_OMIT_TX_INFO |
           MT_WFDMA0_GLO_CFG_OMIT_RX_INFO | MT_WFDMA0_GLO_CFG_OMIT_RX_INFO_PFET2,
       3}, /* clear TX/RX DMA EN */
      {rst_off, MT_WFDMA0_RST_DMASHDL_ALL_RST | MT_WFDMA0_RST_LOGIC_RST,
       3}, /* hold WFDMA logic & DMASHDL in reset */
      {MT_HIF_REMAP_L1, l1_wfsys, 1}, /* point L1 remap window to MT_WFSYS_SW_RST_B */
      {wfsys_off, WFSYS_SW_RST_B, 3}, /* hold WFSYS in reset on crash */
  };
  if (!_proxy.set_close_ops(close_ops)) {
    error = "register proxy refused the WFDMA shutdown sequence";
    return false;
  }

  if (!dma_disable(true, error)) return false;

  if (!alloc_tx_ring(_tx_data, MT_TX_RING_BASE + MT7921_TXQ_BAND0 * MT_RING_STRIDE, 256, true,
                     error))
    return false;
  wr(MT_WFDMA0_TX_RING0_EXT_CTRL, 0x4);

  if (!alloc_tx_ring(_tx_mcu, MT_TX_RING_BASE + MT7921_TXQ_MCU_WM * MT_RING_STRIDE, 64, false,
                     error))
    return false;
  if (!alloc_tx_ring(_tx_fwdl, MT_TX_RING_BASE + MT7921_TXQ_FWDL * MT_RING_STRIDE, 64, false,
                     error))
    return false;

  if (!alloc_rx_ring(_rx_mcu, MT_RX_EVENT_RING_BASE, 16, error)) return false;
  if (!alloc_rx_ring(_rx_mcu_wa, MT_RX_MCU_WA_RING_BASE, 128, error)) return false;
  if (!alloc_rx_ring(_rx_data, MT_RX_DATA_RING_BASE, 512, error)) return false;

  _dma.trim();
  log("WFDMA rings allocated (" + std::to_string(_dma.pages_used()) + " pages used)");

  return dma_enable(error);
}

void MtkDevice::tx_ring_reclaim(Ring &r) {
  auto *d = r.descs();
  while (r.tail != r.head) {
    const uint32_t ctrl = *static_cast<const volatile uint32_t *>(&d[r.tail].ctrl);
    if (!(ctrl & MT_DMA_CTL_DMA_DONE)) break;
    r.tail = (r.tail + 1) % r.count;
  }
}

bool MtkDevice::tx_ring_push(Ring &r, const void *data, size_t len, bool wait_done) {
  if (len == 0 || len > DmaPool32::kPageBytes) return false;
  if (!is_mt7925()) tx_ring_reclaim(r);
  const uint32_t next = (r.head + 1) % r.count;
  if (next == r.tail) return false;

  const uint32_t idx = r.head;
  std::memcpy(r.bufs[idx].va, data, len);

  MtkDesc *d = r.descs();
  d[idx].buf0 = r.bufs[idx].pa;
  d[idx].buf1 = 0;
  d[idx].info = 0;
  plat::mem_barrier();
  d[idx].ctrl = field_prep(MT_DMA_CTL_SD_LEN0, static_cast<uint32_t>(len)) | MT_DMA_CTL_LAST_SEC0;
  plat::mem_barrier();

  r.head = next;
  wr(r.reg_base + 0x8, r.head);

  if (wait_done && is_mt7925()) {
    // Connac3 consumes TX15/TX16 through the device index. A descriptor's
    // DMA_DONE flag alone does not prove that this ring can be reused.
    if (!poll_reg(r.reg_base + 0xc, UINT32_MAX, r.head, 1000)) {
      log("MT7925 DMA completion timeout at ring " + hex32(r.reg_base));
      return false;
    }
    plat::mem_barrier();
    d[idx].ctrl = MT_DMA_CTL_DMA_DONE;
    r.tail = r.head;
    return true;
  }
  if (wait_done) {
    const uint64_t deadline = plat::now_ms() + 1000;
    while (!(*static_cast<const volatile uint32_t *>(&d[idx].ctrl) & MT_DMA_CTL_DMA_DONE)) {
      if (_stopping && _stopping()) return false;
      if (plat::now_ms() >= deadline) {
        log("tx_ring_push timeout ring=" + hex32(r.reg_base) +
            " base=" + hex32(rr(r.reg_base + 0x0)) +
            " cnt=" + std::to_string(rr(r.reg_base + 0x4)) +
            " cidx=" + std::to_string(rr(r.reg_base + 0x8)) +
            " didx=" + std::to_string(rr(r.reg_base + 0xc)) +
            " ext17=" + hex32(rr(MT_WFDMA0_TX_RING17_EXT_CTRL)) +
            " ctrl=" + hex32(d[idx].ctrl) +
            " glo=" + hex32(rr(MT_WFDMA0_GLO_CFG)) +
            " ext0=" + hex32(rr(MT_WFDMA0_GLO_CFG_EXT0)) +
            " int_sta=" + hex32(rr(MT_WFDMA0_HOST_INT_STA)) +
            " dmashdl=" + hex32(rr(MT_DMASHDL_SW_CONTROL)) +
            " hif_misc=" + hex32(rr(MT_WFDMA_EXT_CSR_HIF_MISC)) +
            " pcie_sta=" + hex32(_proxy.read32(0x11004)) +
            " pcie_devsta=" + hex32(_proxy.read32(0x11088)));
        return false;
      }
      plat::sleep_ms(0);
    }
    tx_ring_reclaim(r);
  }
  return true;
}

bool MtkDevice::rx_ring_pop(Ring &r, std::vector<uint8_t> &out, bool commit) {
  static constexpr size_t kMaxReasmBytes = 12288;
  MtkDesc *d = r.descs();
  out.clear();
  for (uint32_t scanned = 0; scanned < r.count; ++scanned) {
    const uint32_t idx = r.tail;
    const uint32_t ctrl = *static_cast<const volatile uint32_t *>(&d[idx].ctrl);
    if (!(ctrl & MT_DMA_CTL_DMA_DONE)) return false;
    if (is_mt7925() && !r.rx_didx.ready(idx, r.count, [&] { return rr(r.reg_base + 0xc); }))
      return false;

    plat::mem_barrier();
    const uint32_t len = field_get(MT_DMA_CTL_SD_LEN0, ctrl);
    const bool last_sec = (ctrl & MT_DMA_CTL_LAST_SEC0) != 0;

    if (r.rx_reasm_drop) {
      if (last_sec) r.rx_reasm_drop = false;
    } else if (len > 0 && len <= DmaPool32::kPageBytes) {
      if (r.rx_reasm.empty() && last_sec) {
        /* Fast path: single-descriptor frame (no extra copy). */
        out.assign(r.bufs[idx].va, r.bufs[idx].va + len);
      } else {
        /* Multi-descriptor RX A-MSDU fragment (up to 12 KiB). */
        if (r.rx_reasm.size() + len <= kMaxReasmBytes) {
          r.rx_reasm.insert(r.rx_reasm.end(), r.bufs[idx].va, r.bufs[idx].va + len);
          if (last_sec && !r.rx_reasm.empty()) {
            out.swap(r.rx_reasm);
            r.rx_reasm.clear();
          }
        } else {
          r.rx_reasm.clear();
          if (!last_sec) r.rx_reasm_drop = true;
        }
      }
    } else {
      r.rx_reasm.clear();
      if (!last_sec) r.rx_reasm_drop = true;
    }

    /* Re-arm descriptor and advance head/tail; optionally defer cpu_idx MMIO doorbell. */
    d[idx].buf0 = r.bufs[idx].pa;
    d[idx].buf1 = 0;
    d[idx].info = 0;
    plat::mem_barrier();
    d[idx].ctrl = field_prep(MT_DMA_CTL_SD_LEN0, static_cast<uint32_t>(DmaPool32::kPageBytes));
    plat::mem_barrier();

    r.head = idx;
    r.tail = (r.tail + 1) % r.count;
    if (commit) wr(r.reg_base + 0x8, r.head);

    if (last_sec) return !out.empty();
  }
  return false;
}

void MtkDevice::rx_ring_commit(Ring &r) {
  wr(r.reg_base + 0x8, r.head);
}

void MtkDevice::close() {
  _probe_complete = false;
  if (is_mt7925()) {
    mt7925_close();
    return;
  }
  if (_dma_running && _proxy.is_open()) {
    if (_verbose) {
      log("close stats: tx_data cidx=" + std::to_string(rr(_tx_data.reg_base + 0x8)) +
          " didx=" + std::to_string(rr(_tx_data.reg_base + 0xc)) +
          " rx_data cidx=" + std::to_string(rr(_rx_data.reg_base + 0x8)) +
          " didx=" + std::to_string(rr(_rx_data.reg_base + 0xc)) +
          " rx_mcu didx=" + std::to_string(rr(_rx_mcu.reg_base + 0xc)) +
          " rx_wa didx=" + std::to_string(rr(_rx_mcu_wa.reg_base + 0xc)) +
          " mib_txtime=" + std::to_string(rr(0x820ed054u) & 0xffffffu) +
          " mib_rxtime=" + std::to_string(rr(0x820ed058u) & 0xffffffu) +
          " RFCR=" + hex32(rr(MT_WF_RFCR_BAND0)) +
          " MDP_DCR0=" + hex32(rr(MT_MDP_DCR0)));
    }
    std::string err;
    /* Stop WFDMA (including full WFDMA logic reset) and wait for TX/RX_DMA_BUSY == 0
     * BEFORE resetting WFSYS and BEFORE DmaPool32 frees any AWE physical pages (#72). */
    (void)dma_disable(true, err);
    if (wfsys_reset(err)) {
      /* Chip is cleanly halted and back in ROM-ready state; clear crash-only close_ops
       * so RpEvtFileCleanup does not re-assert WFSYS reset on normal handle close. */
      if (!_proxy.set_close_ops({})) log("register proxy retained its WFDMA shutdown sequence");
    }
  }
  _dma_running = false;
  _tx_pending_kick = false;
  _fw_loaded = false;
  _rx_path_set = false;
  _sta_iface_up = false;
  _deferred_rx.clear();
  _peers.fill(PeerEntry{});
  _pending_addba.fill(PendingAddba{});
  _pending_tx_addba.fill(PendingAddba{});
}

} // namespace mtk
