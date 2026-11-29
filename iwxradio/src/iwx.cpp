// SPDX-License-Identifier: GPL-2.0-only
/*
 * User-mode Intel 22000-family driver. Derived from itlwm's hal_iwx
 * (ItlIwx.cpp, GPL-2.0, by zxystd, extended by retropineaple's ForbiddenItlwm),
 * which is itself a port of OpenBSD's if_iwx (ISC, Stefan Sperling et al.),
 * which follows Linux iwlwifi (dual BSD/GPL). Function names keep the iwx_
 * vocabulary where a step corresponds one to one, so the two can be read side
 * by side.
 */
#include "iwx.h"

#include "plat.h"

#include <algorithm>
#include <cstddef>
#include <cstdio>
#include <cstring>

#include "iwxreg.h"
#include "iwx_channel.h"
#include "iwx_internal.h"

using namespace iwx_detail;

namespace {
/* struct ieee80211_frame is only used as a flexible array in the header. */
/* The 22000 firmware walks every TFD queue as 256 entries whatever size it is
 * told: a 64-entry ring made it transmit the 192 "frames" of memory behind
 * the ring at every wrap, and assert on one of them (0x4216). The AX210
 * family's pointers run to 65536 and its rings may be smaller: 128, Linux's
 * min_txq_size there, halves the adjacent pages its rings need (issue #11). */
constexpr unsigned kTxQueueSize22000 = IWX_TFD_QUEUE_SIZE_MAX;
constexpr unsigned kTxQueueSizeAx210 = 128;
/* More pages are locked, a batch at a time, until the buffers fit; always
 * leaves at least 1 GiB (or 25% of pre-lock free RAM) for Windows. */
constexpr int kDmaGrowRounds = 12;
/* Pages locked while carving: enough that runs of 8 adjacent frames turn up
 * for the firmware's 32 KiB sections; the rest are returned once carved. */
constexpr size_t kDmaScanPages = 262144; /* 1 GiB, locked for well under a second */
constexpr size_t kDmaMinGrowPages = 16384; /* 64 MiB minimum partial grow step */
constexpr size_t kDmaMinPages = 8192;
} // namespace

std::string iwx_detail::hex(uint32_t v) {
  char b[16];
  plat_snprintf(b, sizeof(b), "0x%08x", v);
  return b;
}

IwxDevice::~IwxDevice() { stop(); }

/* ---------------------------------------------------------------- registers */

bool IwxDevice::poll_bit(uint32_t reg, uint32_t bits, uint32_t mask, unsigned timeout_us) {
  const uint64_t end = now_us() + timeout_us;
  for (;;) {
    const uint32_t v = rd(reg);
    if (v != 0xffffffffu && (v & mask) == (bits & mask)) return true;
    if (now_us() >= end || _proxy.failed()) return false;
    delay_us(10);
  }
}

bool IwxDevice::nic_lock() {
  if (_nic_locks > 0) {
    _nic_locks++;
    return true;
  }
  if (bz()) {
    setb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_BZ_MAC_ACCESS_REQ);
    delay_us(2);
    if (poll_bit(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_MAC_STATUS,
                 IWX_CSR_GP_CNTRL_REG_FLAG_MAC_STATUS, 150000)) {
      _nic_locks++;
      return true;
    }
    _log("acquiring the device (Bz MAC access) failed");
    return false;
  }
  setb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_MAC_ACCESS_REQ);
  delay_us(2);
  if (poll_bit(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_VAL_MAC_ACCESS_EN,
               IWX_CSR_GP_CNTRL_REG_FLAG_MAC_CLOCK_READY |
                   IWX_CSR_GP_CNTRL_REG_FLAG_GOING_TO_SLEEP,
               150000)) {
    _nic_locks++;
    return true;
  }
  _log("acquiring the device (MAC access) failed");
  return false;
}

void IwxDevice::nic_unlock() {
  if (_nic_locks > 0 && --_nic_locks == 0)
    clrb(IWX_CSR_GP_CNTRL,
         bz() ? IWX_CSR_GP_CNTRL_REG_FLAG_BZ_MAC_ACCESS_REQ : IWX_CSR_GP_CNTRL_REG_FLAG_MAC_ACCESS_REQ);
}

void IwxDevice::sw_reset() {
  if (bz()) {
    setb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_SW_RESET);
    delay_us(20000);
  } else {
    setb(IWX_CSR_RESET, IWX_CSR_RESET_REG_FLAG_SW_RESET);
    delay_us(5000);
  }
}

void IwxDevice::ring_rx_doorbell(unsigned idx) {
  if (bz()) wr(IWX_HBUS_TARG_WRPTR, idx | IWX_HBUS_TARG_WRPTR_RX_Q(0));
  else wr(IWX_RFH_Q0_FRBDCB_WIDX_TRG, idx);
}

/* The two accesses of a peripheral read go in one proxy call. */
uint32_t IwxDevice::read_prph(uint32_t addr) {
  std::vector<RegOp> ops{
      {IWX_HBUS_TARG_PRPH_RADDR, (addr & (gen3() ? 0x00ffffffu : 0x000fffffu)) | (3u << 24), 1},
      {IWX_HBUS_TARG_PRPH_RDAT, 0, 0}};
  return _proxy.batch(ops) ? ops[1].value : 0xffffffffu;
}

void IwxDevice::write_prph(uint32_t addr, uint32_t value) {
  std::vector<RegOp> ops{
      {IWX_HBUS_TARG_PRPH_WADDR, (addr & (gen3() ? 0x00ffffffu : 0x000fffffu)) | (3u << 24), 1},
      {IWX_HBUS_TARG_PRPH_WDAT, value, 1}};
  _proxy.batch(ops);
}

void IwxDevice::set_bits_prph(uint32_t addr, uint32_t bits) {
  if (nic_lock()) {
    write_prph(addr, read_prph(addr) | bits);
    nic_unlock();
  }
}

void IwxDevice::clear_bits_prph(uint32_t addr, uint32_t bits) {
  if (nic_lock()) {
    write_prph(addr, read_prph(addr) & ~bits);
    nic_unlock();
  }
}

/* ----------------------------------------------------------------- bring-up */

bool IwxDevice::identify(std::string &error) {
  if (_proxy.vendor() != 0x8086) {
    error = "the card bound to the proxy is not an Intel device";
    return false;
  }
  _hw_rev_raw = rd(IWX_CSR_HW_REV);
  if (_hw_rev_raw == 0xffffffffu) {
    error = "the card does not answer (CSR_HW_REV reads all ones)";
    return false;
  }
  /* 8000 family and later: the step is in bits 0-1; keep the old layout. */
  _hw_rev = (_hw_rev_raw & 0xfff0) | (IWX_CSR_HW_REV_STEP(_hw_rev_raw << 2) << 2);
  _hw_rf_id = rd(IWX_CSR_HW_RF_ID);
  /* The card's family, transport parameters and firmware (iwx_attach's
   * iwx_devices / iwl_dev_info_table walk, cards.h). */
  const uint16_t device = _opt.family_device ? _opt.family_device : static_cast<uint16_t>(_proxy.device());
  _card = cards::select(device, _hw_rev, _hw_rf_id);
  _log("card " + hex(_proxy.vendor()) + ":" + hex(_proxy.device()) + " subsystem " +
       hex(_proxy.subsystem()) + ", hw_rev " + hex(_hw_rev_raw) + " rf_id " + hex(_hw_rf_id) +
       (_opt.family_device ? ", run as " + hex(_opt.family_device) + " (model chosen in settings)" : ""));
  if (!_card.known) {
    error = "unsupported card: " + _card.why;
    return false;
  }
  _fw_name = _card.firmware;
  _integrated = _card.integrated;
  _log(_card.name + (_card.bz ? " (Bz family" : _card.ax210 ? " (AX210 family" : " (22000 family") +
       (_integrated ? ", integrated)" : ", discrete)") + ", firmware " + _fw_name +
       (_card.pnvm.empty() ? "" : " + " + _card.pnvm) +
       (_card.tested ? "" : "; this card has not been tested with nekodrop"));
  return true;
}

bool IwxDevice::alloc_rings(std::string &error) {
  if (!_dma.init(kDmaScanPages, kDmaMinPages, error)) return false;
  /* What needs physically adjacent frames, in pages: each multi-page
   * firmware section, the descriptor rings, the receive lists and the PNVM. */
  const auto pages_of = [](size_t bytes) { return (bytes + DmaPool::kPageBytes - 1) / DmaPool::kPageBytes; };
  const unsigned tx_count = gen3() ? kTxQueueSizeAx210 : kTxQueueSize22000;
  const unsigned cmd_count = gen3() ? IWX_CMD_QUEUE_SIZE_GEN3 : IWX_CMD_QUEUE_SIZE;
  const size_t rx_used_elem = bz()     ? sizeof(iwx_rx_completion_desc_bz)
                              : gen3() ? sizeof(iwx_rx_completion_desc)
                                       : sizeof(uint32_t);
  const size_t bc_tbl_size = bz() ? sizeof(iwx_bz_bc_tbl)
                                  : std::max(sizeof(iwx_agn_scd_bc_tbl), sizeof(iwx_gen3_bc_tbl));
  std::vector<size_t> need;
  for (const auto &sec : _fw.regular) need.push_back(pages_of(sec.len));
  need.push_back(pages_of(_fw.iml_len));
  need.push_back(pages_of(cmd_count * sizeof(iwx_tfh_tfd)));
  need.push_back(pages_of(tx_count * sizeof(iwx_tfh_tfd)));
  need.push_back(pages_of(tx_count * sizeof(iwx_tfh_tfd)));
  if (_opt.aggregate) need.push_back(pages_of(tx_count * sizeof(iwx_tfh_tfd)));
  if (bz()) {
    for (int i = 0; i < (_opt.aggregate ? 4 : 3); i++) need.push_back(pages_of(bc_tbl_size));
  }
  need.push_back(pages_of(IWX_RX_MQ_RING_COUNT * rx_used_elem));
  need.push_back(pages_of(IWX_RX_MQ_RING_COUNT * (gen3() ? sizeof(iwx_rx_transfer_desc) : sizeof(uint64_t))));
  if (gen3()) {
    if (_fw.has_capa(IWX_UCODE_TLV_CAPA_FRAGMENTED_PNVM_IMG) && _fw.pnvm && _fw.pnvm_len) {
      for (size_t sz : pnvm_max_chunks(_fw.pnvm, _fw.pnvm_len, cards::mac_type(_hw_rev), cards::rf_type(_hw_rf_id)))
        need.push_back(pages_of(sz));
    } else {
      need.push_back(kPnvmPagesMax);
    }
  }
  const auto report = [&](const char *what) {
    _log(std::string("DMA: ") + what + " " + std::to_string(_dma.pages_locked()) + " pages, longest physical run " +
         std::to_string(_dma.longest_run()) + " pages, " + std::to_string(_dma.runs_of(8)) + " runs of 8+; " +
         (_dma.fits(need) ? "enough" : "not enough") + " for this card's " +
         std::to_string(std::count_if(need.begin(), need.end(), [](size_t n) { return n > 1; })) +
         " multi-page buffers");
  };
  report("locked");
  /* A long-running PC's free memory (especially with Hyper-V/WSL/VMware, #30)
   * can be so scattered that 1-2 GiB holds few runs of adjacent frames. Lock
   * more while always keeping max(1 GiB, 25% of pre-lock free RAM) for Windows;
   * trim() returns ~99.5% of these pages within a second. */
  for (int round = 0; round < kDmaGrowRounds && !_dma.fits(need); round++) {
    const uint64_t locked = uint64_t(_dma.pages_locked()) * DmaPool::kPageBytes;
    const uint64_t avail = DmaPool::available_bytes();
    const uint64_t pre_lock_free = locked + avail;
    const uint64_t reserve_for_os = std::max<uint64_t>(1024ULL << 20, pre_lock_free / 4);
    const uint64_t headroom = avail > reserve_for_os ? avail - reserve_for_os : 0;
    const size_t step_pages = static_cast<size_t>(
        std::min<uint64_t>(kDmaScanPages, headroom / DmaPool::kPageBytes));
    if (step_pages < kDmaMinGrowPages) {
      _log("DMA: not locking more; Windows has " + std::to_string(avail >> 20) + " MiB free");
      break;
    }
    std::string why;
    if (!_dma.grow(step_pages, why)) {
      _log("DMA: " + why);
      break;
    }
    report("grew to");
  }
  _rx_buf_bytes = IWX_RBUF_SIZE;
  bool use_8k_rx = false;
  if (_opt.he80) {
    std::vector<size_t> probe = need;
    probe.insert(probe.end(), IWX_RX_MQ_RING_COUNT, size_t(2));
    use_8k_rx = _dma.fits(probe);
    if (use_8k_rx) {
      need = std::move(probe);
      _rx_buf_bytes = 8192;
      _log("rx: 8 KiB DMA buffers enabled (A-MSDU high-throughput)");
    } else {
      _log("rx: keeping 4 KiB DMA buffers (insufficient 2-page contiguous runs)");
    }
  }
#ifndef NEKO_KERNEL
  if (!_dma.reserve_runs(need))
    _log("DMA: not enough free runs to reserve all rings and firmware sections");
#endif

  if (!_deferred_rx.init(_rx_buf_bytes)) {
    error = "out of memory";
    return false;
  }
  _ctxt_info = _dma.alloc(std::max(sizeof(iwx_context_info), sizeof(iwx_context_info_gen3)), 4096);
  /* Receive: free list, used list, status word, 512 buffers (4 KiB default, 8 KiB with --he80). */
  _rx_free = _dma.alloc(IWX_RX_MQ_RING_COUNT * (gen3() ? sizeof(iwx_rx_transfer_desc) : sizeof(uint64_t)), 256);
  _rx_used = _dma.alloc(IWX_RX_MQ_RING_COUNT * rx_used_elem, 256);
  _rx_stat = _dma.alloc(sizeof(iwx_rb_status), 16);
  if (!_ctxt_info || !_rx_free || !_rx_used || !_rx_stat) {
    error = "out of DMA memory for the rings";
    return false;
  }
  _rx_bufs.resize(IWX_RX_MQ_RING_COUNT);
  for (unsigned i = 0; i < IWX_RX_MQ_RING_COUNT; i++) {
    _rx_bufs[i] = _rx_buf_bytes == 8192 ? _dma.alloc(8192, 4096) : _dma.alloc_page();
    if (!_rx_bufs[i]) {
      error = "out of DMA memory for receive buffers";
      return false;
    }
    post_rx_buf(i);
  }

  const auto make_ring = [&](TxRing &ring, unsigned count, unsigned qid, size_t payload) {
    ring.count = count;
    ring.qid = qid;
    ring.desc = _dma.alloc(count * sizeof(iwx_tfh_tfd), bz() ? 4096 : 256);
    ring.bc_tbl = _dma.alloc(bc_tbl_size, bz() ? 4096 : 1024);
    bool ok = ring.desc && ring.bc_tbl;
    if (payload) {
      /* Data ring: a page per slot for the TX command and one for the
       * payload, so only the descriptors need adjacent frames. */
      ring.payload.resize(count);
      ring.cmd_slot.resize(count);
      for (auto &slot : ring.payload) ok = ok && (slot = _dma.alloc_page());
      for (auto &slot : ring.cmd_slot) ok = ok && (slot = _dma.alloc_page());
    }
    /* The command ring's commands each take a page of _cmd_big: 128 commands
     * side by side needed 11 adjacent pages (issue #11). */
    return ok;
  };
  /* The AX210 family's command ring is 128 entries (IWX_CMD_QUEUE_SIZE_GEN3,
   * the size the gen3 context info announces); upstream's 1024-entry data
   * rings would need 64 physically adjacent pages for the descriptors alone. */
  if (!make_ring(_cmdq, cmd_count, IWX_DQA_CMD_QUEUE, 0) ||
      !make_ring(_dataq, tx_count, 0, kTxPayloadSlot) ||
      !make_ring(_staq, tx_count, 0, kTxPayloadSlot)) {
    error = "out of DMA memory for the transmit rings (longest remaining run of adjacent pages: " +
            std::to_string(_dma.longest_run()) + "; " + std::to_string(pages_of(tx_count * sizeof(iwx_tfh_tfd))) +
            " needed)";
    return false;
  }
  /* Experimental A-MPDU sending: its own ring for the peer's TID 0. Only when
   * asked for, so the default memory need is unchanged; without it the radio
   * just sends as before. */
  if (_opt.aggregate && !make_ring(_aggq, tx_count, 0, kTxPayloadSlot)) {
    _log("aggregate: no DMA memory for its ring; sending without A-MPDU");
    _aggq = TxRing{};
  }
  _cmd_slots.resize(cmd_count);
  _cmd_big.resize(cmd_count);
  for (auto &big : _cmd_big) {
    big = _dma.alloc_page();
    if (!big) {
      error = "out of DMA memory for command buffers";
      return false;
    }
  }
  return true;
}

bool IwxDevice::set_hw_ready() {
  setb(IWX_CSR_HW_IF_CONFIG_REG, IWX_CSR_HW_IF_CONFIG_REG_BIT_NIC_READY);
  const bool ready = poll_bit(IWX_CSR_HW_IF_CONFIG_REG, IWX_CSR_HW_IF_CONFIG_REG_BIT_NIC_READY,
                              IWX_CSR_HW_IF_CONFIG_REG_BIT_NIC_READY, 50);
  if (ready) setb(IWX_CSR_MBOX_SET_REG, IWX_CSR_MBOX_SET_REG_OS_ALIVE);
  return ready;
}

bool IwxDevice::prepare_card_hw() {
  if (set_hw_ready()) return true;
  setb(IWX_CSR_DBG_LINK_PWR_MGMT_REG, IWX_CSR_RESET_LINK_PWR_MGMT_DISABLED);
  delay_us(1000);
  for (int tries = 0; tries < 10; tries++) {
    setb(IWX_CSR_HW_IF_CONFIG_REG, IWX_CSR_HW_IF_CONFIG_REG_PREPARE);
    const uint64_t end = now_us() + 150000;
    do {
      if (rd(IWX_CSR_HW_IF_CONFIG_REG) == 0xffffffffu) return false;
      if (set_hw_ready()) return true;
      delay_us(200);
    } while (now_us() < end);
    delay_us(25000);
  }
  return false;
}

void IwxDevice::clear_persistence_bit() {
  if (gen3()) return;
  const uint32_t hpm = read_prph(IWX_HPM_DEBUG);
  if (hpm != 0xa5a5a5a0 && (hpm & IWX_PERSISTENCE_BIT)) {
    if (read_prph(IWX_PREG_PRPH_WPROT_22000) & IWX_PREG_WFPM_ACCESS) {
      _log("cannot clear the persistence bit");
      return;
    }
    write_prph(IWX_HPM_DEBUG, hpm & ~IWX_PERSISTENCE_BIT);
  }
}

void IwxDevice::force_power_gating() {
  set_bits_prph(IWX_HPM_HIPM_GEN_CFG, IWX_HPM_HIPM_GEN_CFG_CR_FORCE_ACTIVE);
  delay_us(20);
  set_bits_prph(IWX_HPM_HIPM_GEN_CFG,
                IWX_HPM_HIPM_GEN_CFG_CR_PG_EN | IWX_HPM_HIPM_GEN_CFG_CR_SLP_EN);
  delay_us(20);
  clear_bits_prph(IWX_HPM_HIPM_GEN_CFG, IWX_HPM_HIPM_GEN_CFG_CR_FORCE_ACTIVE);
}

bool IwxDevice::apm_init() {
  setb(IWX_CSR_GIO_CHICKEN_BITS, IWX_CSR_GIO_CHICKEN_BITS_REG_BIT_L1A_NO_L0S_RX);
  setb(IWX_CSR_DBG_HPET_MEM_REG, IWX_CSR_DBG_HPET_MEM_REG_VAL);
  setb(IWX_CSR_HW_IF_CONFIG_REG, IWX_CSR_HW_IF_CONFIG_REG_BIT_HAP_WAKE_L1A);
  /* iwx_apm_config also clears ASPM in PCI config space, which a UMDF
   * driver cannot reach; the L0s bit here is the part within the BAR. */
  setb(IWX_CSR_GIO_REG, IWX_CSR_GIO_REG_VAL_L0S_DISABLED);
  if (bz()) {
    setb(IWX_CSR_GP_CNTRL,
         IWX_CSR_GP_CNTRL_REG_FLAG_BZ_MAC_ACCESS_REQ | IWX_CSR_GP_CNTRL_REG_FLAG_MAC_INIT);
    if (!poll_bit(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_MAC_STATUS,
                  IWX_CSR_GP_CNTRL_REG_FLAG_MAC_STATUS, 25000)) {
      _log("timeout waiting for the Bz MAC clock to stabilise");
      return false;
    }
    return true;
  }
  setb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_INIT_DONE);
  if (!poll_bit(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_MAC_CLOCK_READY,
                IWX_CSR_GP_CNTRL_REG_FLAG_MAC_CLOCK_READY, 25000)) {
    _log("timeout waiting for the clock to stabilise");
    return false;
  }
  return true;
}

void IwxDevice::apm_stop() {
  setb(IWX_CSR_DBG_LINK_PWR_MGMT_REG, IWX_CSR_RESET_LINK_PWR_MGMT_DISABLED);
  setb(IWX_CSR_HW_IF_CONFIG_REG,
       IWX_CSR_HW_IF_CONFIG_REG_PREPARE | IWX_CSR_HW_IF_CONFIG_REG_ENABLE_PME);
  delay_us(1000);
  clrb(IWX_CSR_DBG_LINK_PWR_MGMT_REG, IWX_CSR_RESET_LINK_PWR_MGMT_DISABLED);
  delay_us(5000);
  if (bz()) {
    setb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_BUS_MASTER_DISABLE_REQ);
    if (!poll_bit(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_BUS_MASTER_DISABLE_STATUS,
                  IWX_CSR_GP_CNTRL_REG_FLAG_BUS_MASTER_DISABLE_STATUS, 100))
      _log("timeout waiting for the Bz bus master to stop");
    delay_us(20000);
    clrb(IWX_CSR_GP_CNTRL,
         IWX_CSR_GP_CNTRL_REG_FLAG_MAC_INIT | IWX_CSR_GP_CNTRL_REG_FLAG_BZ_MAC_ACCESS_REQ);
    return;
  }
  setb(IWX_CSR_RESET, IWX_CSR_RESET_REG_FLAG_STOP_MASTER);
  if (!poll_bit(IWX_CSR_RESET, IWX_CSR_RESET_REG_FLAG_MASTER_DISABLED,
                IWX_CSR_RESET_REG_FLAG_MASTER_DISABLED, 100))
    _log("timeout waiting for the bus master to stop");
  clrb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_INIT_DONE);
}

/* Nothing here takes interrupts: every cause stays masked, so the card never
 * raises a line no handler listens to. CSR_INT still latches the causes. */
void IwxDevice::mask_interrupts() {
  wr(IWX_CSR_INT_MASK, 0);
  wr(IWX_CSR_INT, ~0u);
  wr(IWX_CSR_FH_INT_STATUS, ~0u);
  wr(IWX_CSR_MSIX_FH_INT_MASK_AD, ~0u);
  wr(IWX_CSR_MSIX_HW_INT_MASK_AD, ~0u);
}

bool IwxDevice::start_hw() {
  if (!prepare_card_hw()) {
    _log("the card did not become ready");
    return false;
  }
  clear_persistence_bit();
  sw_reset();
  if (_integrated && !gen3()) {
    setb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_INIT_DONE);
    delay_us(20);
    if (!poll_bit(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_MAC_CLOCK_READY,
                  IWX_CSR_GP_CNTRL_REG_FLAG_MAC_CLOCK_READY, 25000)) {
      _log("timeout waiting for the clock before power gating");
      return false;
    }
    force_power_gating();
    setb(IWX_CSR_RESET, IWX_CSR_RESET_REG_FLAG_SW_RESET);
    delay_us(5000);
  }
  if (!apm_init()) return false;
  /* MSI rather than MSI-X causes, so CSR_INT reports them (iwx_conf_msix_hw
   * with sc_msix = 0). */
  if (nic_lock()) {
    write_umac_prph(IWX_UREG_CHICK, IWX_UREG_CHICK_MSI_ENABLE);
    nic_unlock();
  }
  mask_interrupts();
  setb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_RFKILL_WAKE_L1A_EN);
  const bool rfkill = (rd(IWX_CSR_GP_CNTRL) & IWX_CSR_GP_CNTRL_REG_FLAG_HW_RF_KILL_SW) == 0;
  if (rfkill) _log("warning: the hardware radio switch reports the radio off");
  return true;
}

void IwxDevice::nic_config() {
  const uint32_t cfg = _fw.phy_config;
  const uint32_t radio_type = (cfg & IWX_FW_PHY_CFG_RADIO_TYPE) >> IWX_FW_PHY_CFG_RADIO_TYPE_POS;
  const uint32_t radio_step = (cfg & IWX_FW_PHY_CFG_RADIO_STEP) >> IWX_FW_PHY_CFG_RADIO_STEP_POS;
  const uint32_t radio_dash = (cfg & IWX_FW_PHY_CFG_RADIO_DASH) >> IWX_FW_PHY_CFG_RADIO_DASH_POS;
  uint32_t reg = 0;
  reg |= IWX_CSR_HW_REV_STEP(_hw_rev) << IWX_CSR_HW_IF_CONFIG_REG_POS_MAC_STEP;
  reg |= IWX_CSR_HW_REV_DASH(_hw_rev) << IWX_CSR_HW_IF_CONFIG_REG_POS_MAC_DASH;
  reg |= radio_type << IWX_CSR_HW_IF_CONFIG_REG_POS_PHY_TYPE;
  reg |= radio_step << IWX_CSR_HW_IF_CONFIG_REG_POS_PHY_STEP;
  reg |= radio_dash << IWX_CSR_HW_IF_CONFIG_REG_POS_PHY_DASH;
  const uint32_t mask =
      IWX_CSR_HW_IF_CONFIG_REG_MSK_MAC_DASH | IWX_CSR_HW_IF_CONFIG_REG_MSK_MAC_STEP |
      IWX_CSR_HW_IF_CONFIG_REG_MSK_PHY_STEP | IWX_CSR_HW_IF_CONFIG_REG_MSK_PHY_DASH |
      IWX_CSR_HW_IF_CONFIG_REG_MSK_PHY_TYPE | IWX_CSR_HW_IF_CONFIG_REG_BIT_RADIO_SI |
      IWX_CSR_HW_IF_CONFIG_REG_BIT_MAC_SI;
  wr(IWX_CSR_HW_IF_CONFIG_REG, (rd(IWX_CSR_HW_IF_CONFIG_REG) & ~mask) | reg);
}

void IwxDevice::set_ltr() {
  if (bz()) return; /* Linux iwl_pcie_set_ltr skips Bz */
  const uint32_t ltr =
      IWX_CSR_LTR_LONG_VAL_AD_NO_SNOOP_REQ |
      (IWX_CSR_LTR_LONG_VAL_AD_SCALE_USEC << 26) /* NO_SNOOP_SCALE */ |
      (250u << 16) /* NO_SNOOP_VAL */ | IWX_CSR_LTR_LONG_VAL_AD_SNOOP_REQ |
      (IWX_CSR_LTR_LONG_VAL_AD_SCALE_USEC << 10) /* SNOOP_SCALE */ | 250u;
  /* Discrete cards take it in a CSR, integrated 22000 parts in the HPM;
   * integrated AX210 parts leave it to the firmware (iwx_set_ltr). */
  if (!_integrated) {
    wr(IWX_CSR_LTR_LONG_VAL_AD, ltr);
  } else if (!gen3()) {
    if (nic_lock()) {
      write_prph(IWX_HPM_MAC_LTR_CSR, IWX_HPM_MAC_LRT_ENABLE_ALL);
      write_prph(IWX_HPM_UMAC_LTR, ltr);
      nic_unlock();
    }
  }
}

bool IwxDevice::open(const Options &options, std::string &error) {
  _opt = options;
  if (!_proxy.open(error)) return false;
  if (!identify(error)) return false;
  std::string path = _opt.firmware_dir;
  if (!path.empty() && path.back() != '\\' && path.back() != '/') path += '\\';
  if (!_fw.load(path + _fw_name, error)) return false;
  if (!alloc_rings(error)) return false;
  if (!start_hw()) {
    error = "hardware start failed";
    return false;
  }
  if (!load_firmware(error)) {
    dump_error_tables();
    stop();
    return false;
  }
  _open = true;
  if (!run_init_sequence(error)) {
    dump_error_tables();
    stop();
    return false;
  }
  return true;
}

void IwxDevice::stop() {
  if (!_proxy.is_open()) return;
  if (_open || !_fw_sections.empty()) {
    /* iwx_stop_device: stop receive DMA, then the bus master, then reset. */
    if (nic_lock()) {
      if (gen3()) write_umac_prph(IWX_RFH_RXF_DMA_CFG_GEN3, 0);
      else write_prph(IWX_RFH_RXF_DMA_CFG, 0);
      for (int i = 0; i < 100; i++) {
        const uint32_t v = gen3() ? read_umac_prph(IWX_RFH_GEN_STATUS_GEN3) : read_prph(IWX_RFH_GEN_STATUS);
        if (v == 0xffffffffu || (v & IWX_RXF_DMA_IDLE)) break;
        delay_us(10);
      }
      nic_unlock();
    }
    clrb(IWX_CSR_GP_CNTRL,
         bz() ? IWX_CSR_GP_CNTRL_REG_FLAG_BZ_MAC_ACCESS_REQ : IWX_CSR_GP_CNTRL_REG_FLAG_MAC_ACCESS_REQ);
    _nic_locks = 0;
    apm_stop();
    sw_reset();
    mask_interrupts();
    prepare_card_hw();
  }
#ifdef NEKO_KERNEL
  /* Replay while the BAR is mapped and the common buffers are still alive,
   * including bring-up failures that destroy a partially opened device. */
  NekoGlueRunCloseOps();
#else
  _proxy.set_close_ops({});
#endif
  _open = false;
  _phy_added = _mac_added = _binding_added = _link_added = _link_active = _sta_added = _queue_enabled = false;
  _sta_link_added = _sta_link_active = false;
  _use_mld = false;
  _ba_station = _agg_queue_enabled = _agg_active = false;
}

bool IwxDevice::read_mem(uint32_t addr, uint32_t *out, unsigned dwords) {
  if (!nic_lock()) return false;
  std::vector<RegOp> ops;
  ops.push_back({IWX_HBUS_TARG_MEM_RADDR, addr, 1});
  for (unsigned i = 0; i < dwords; i++) ops.push_back({IWX_HBUS_TARG_MEM_RDAT, 0, 0});
  const bool ok = _proxy.batch(ops);
  nic_unlock();
  if (!ok) return false;
  for (unsigned i = 0; i < dwords; i++) out[i] = ops[i + 1].value;
  return true;
}

namespace {
const char *error_name(uint32_t id) {
  static const struct { uint32_t num; const char *name; } names[] = {
      {0x34, "NMI_INTERRUPT_WDG"}, {0x35, "SYSASSERT"}, {0x37, "UCODE_VERSION_MISMATCH"},
      {0x38, "BAD_COMMAND"}, {0x39, "BAD_COMMAND"}, {0x3C, "NMI_INTERRUPT_DATA_ACTION_PT"},
      {0x3D, "FATAL_ERROR"}, {0x46, "NMI_TRM_HW_ERR"}, {0x4C, "NMI_INTERRUPT_TRM"},
      {0x54, "NMI_INTERRUPT_BREAK_POINT"}, {0x5C, "NMI_INTERRUPT_WDG_RXF_FULL"},
      {0x64, "NMI_INTERRUPT_WDG_NO_RBD_RXF_FULL"}, {0x66, "NMI_INTERRUPT_HOST"},
      {0x70, "NMI_INTERRUPT_LMAC_FATAL"}, {0x71, "NMI_INTERRUPT_UMAC_FATAL"},
      {0x73, "NMI_INTERRUPT_OTHER_LMAC_FATAL"}, {0x7C, "NMI_INTERRUPT_ACTION_PT"},
      {0x84, "NMI_INTERRUPT_UNKNOWN"}, {0x86, "NMI_INTERRUPT_INST_ACTION_PT"}};
  for (const auto &n : names)
    if (n.num == (id & ~0xf0000000u)) return n.name;
  return "ADVANCED_SYSASSERT";
}
} // namespace

void IwxDevice::check_health() {
  if (!_open || _fw_error) return;
  const uint32_t cause = rd(IWX_CSR_INT);
  if (cause == 0xffffffffu) {
    _log("the card stopped answering (CSR_INT reads all ones)");
    _fw_error = true;
    return;
  }
  const uint32_t hw_cause = bz() ? rd(IWX_CSR_MSIX_HW_INT_CAUSES_AD) : 0u;
  const bool csr_err = (cause & (IWX_CSR_INT_BIT_SW_ERR | IWX_CSR_INT_BIT_HW_ERR)) != 0;
  const bool msix_err = bz() && hw_cause != 0xffffffffu &&
                        (hw_cause & (IWX_MSIX_HW_INT_CAUSES_REG_SW_ERR_BZ | IWX_MSIX_HW_INT_CAUSES_REG_HW_ERR)) != 0;
  if (!csr_err && !msix_err) return;
  _log("firmware/DMA error: CSR_INT " + hex(cause) +
       (bz() ? ", MSIX_HW_CAUSES " + hex(hw_cause) + ", MSIX_FH_CAUSES " +
                   hex(rd(IWX_CSR_MSIX_FH_INT_CAUSES_AD)) + ", GP_CNTRL " + hex(rd(IWX_CSR_GP_CNTRL))
             : "") +
       ", FH_INT_STATUS " + hex(rd(IWX_CSR_FH_INT_STATUS)));
  _fw_error = true;
  dump_error_tables();
}

void IwxDevice::dump_error_tables() {
  if (!_proxy.is_open() || _proxy.failed()) return;
  const auto *stat = reinterpret_cast<volatile iwx_rb_status *>(_rx_stat.va);
  if (stat)
    _log("rx ring: card closed " + std::to_string(le16toh(stat->closed_rb_num) & 0xfff) +
         ", host at " + std::to_string(_rx_cur) + "; tx queue " + std::to_string(_dataq.qid) +
         " cur " + std::to_string(_dataq.cur) + " tail " + std::to_string(_dataq.tail) +
         " queued " + std::to_string(_dataq.queued));
  for (unsigned i = 0; i < 8; i++) {
    const TxHist &h = _tx_hist[(_tx_hist_at + i) % 8];
    if (!h.len) continue;
    char b[128];
    plat_snprintf(b, sizeof(b), "tx history: slot %u len %u hdr %u fc %02x %02x addr1[0] %02x rate 0x%08x",
                  h.slot, h.len, h.hdrlen, h.fc0, h.fc1, h.a1, h.rnf);
    _log(b);
  }
  const uint32_t min_tbl = bz() ? 0xD0000u : 0x400000u;
  auto dump_lmac = [&](const char *label, uint32_t addr) {
    if (addr < min_tbl) return;
    uint32_t t[38] = {};
    if (!read_mem(addr, t, 38)) {
      _log(std::string(label) + " error log unreadable (read_mem failed at " + hex(addr) + ")");
    } else if (t[0]) {
      _log(std::string(label) + " error " + hex(t[1]) + " " + error_name(t[1]) + ": blink2 " +
           hex(t[4]) + " ilink1 " + hex(t[5]) + " ilink2 " + hex(t[6]) + " data1 " + hex(t[7]) +
           " data2 " + hex(t[8]) + " data3 " + hex(t[9]) + " hcmd " + hex(t[23]) + " last_cmd " +
           hex(t[29]));
    } else {
      _log(std::string(label) + " error log valid=0 (at " + hex(addr) + ", raw " + hex(t[1]) +
           " " + hex(t[2]) + " " + hex(t[3]) + ")");
    }
  };
  dump_lmac("LMAC", _lmac_error_table);
  if (_lmac2_error_table >= min_tbl && _lmac2_error_table != _lmac_error_table)
    dump_lmac("LMAC1", _lmac2_error_table);
  if (_umac_error_table >= min_tbl) {
    uint32_t t[15] = {};
    if (!read_mem(_umac_error_table, t, 15)) {
      _log("UMAC error log unreadable (read_mem failed at " + hex(_umac_error_table) + ")");
    } else if (t[0]) {
      _log("UMAC error " + hex(t[1]) + " " + error_name(t[1]) + ": blink1 " + hex(t[2]) +
           " blink2 " + hex(t[3]) + " ilink1 " + hex(t[4]) + " ilink2 " + hex(t[5]) + " data1 " +
           hex(t[6]) + " data2 " + hex(t[7]) + " data3 " + hex(t[8]) + " cmd_header " + hex(t[13]));
    } else {
      _log("UMAC error log valid=0 (at " + hex(_umac_error_table) + ", raw " + hex(t[1]) + " " +
           hex(t[2]) + " " + hex(t[3]) + ")");
    }
  }
  if (nic_lock()) {
    _log("UMAC PC " + hex(read_umac_prph(IWX_UREG_UMAC_CURRENT_PC)) + ", LMAC PC " +
         hex(read_umac_prph(IWX_UREG_LMAC1_CURRENT_PC)));
    nic_unlock();
  }
}
