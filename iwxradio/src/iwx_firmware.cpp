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
uint32_t le32_at(const uint8_t *p) {
  return uint32_t(p[0]) | uint32_t(p[1]) << 8 | uint32_t(p[2]) << 16 | uint32_t(p[3]) << 24;
}

uint16_t le16_at(const uint8_t *p) { return static_cast<uint16_t>(p[0] | p[1] << 8); }
} // namespace

/* Per-chunk maximum SEC_RT sizes across all PNVM_SKU blocks matching (mac, rf),
 * used to pre-allocate fragmented PNVM buffers before DmaPool::trim(). */
std::vector<size_t> iwx_detail::pnvm_max_chunks(const uint8_t *d, size_t len, uint32_t mac, uint32_t rf) {
  std::vector<size_t> best, cur;
  bool in_block = false, hw = false;
  const auto finish = [&] {
    if (!in_block || !hw) return;
    if (cur.size() > best.size()) best.resize(cur.size(), 0);
    for (size_t i = 0; i < cur.size(); i++) best[i] = std::max(best[i], cur[i]);
  };
  while (len >= 8) {
    const uint32_t type = le32_at(d), tl = le32_at(d + 4);
    d += 8;
    len -= 8;
    if (len < tl) break;
    if (type == IWX_UCODE_TLV_PNVM_SKU) {
      finish();
      in_block = true;
      hw = false;
      cur.clear();
    } else if (in_block && type == IWX_UCODE_TLV_HW_TYPE && tl >= 4) {
      hw = hw || (le16_at(d) == mac && le16_at(d + 2) == rf);
    } else if (in_block && type == IWX_UCODE_TLV_SEC_RT && tl >= 4 && le32_at(d) != 0xddddeeee) {
      if (cur.size() < IWX_IPC_DRAM_MAP_ENTRY_NUM_MAX) cur.push_back(tl - 4);
    }
    const size_t step = roundup(tl, 4);
    if (step > len) break;
    d += step;
    len -= step;
  }
  finish();
  return best;
}


/* iwx_start_fw + iwx_ctxt_info_init + iwx_load_firmware, waiting for ALIVE
 * by polling instead of sleeping on the interrupt. */
namespace {
/* The largest PNVM section (SEC_RT data of one PNVM_SKU block) for this MAC
 * and radio type, to reserve its buffer before the SKU is known. */
size_t pnvm_max_section(const RadioBytes &raw, uint32_t mac, uint32_t rf) {
  const auto u32 = [](const uint8_t *p) { return uint32_t(p[0]) | uint32_t(p[1]) << 8 | uint32_t(p[2]) << 16 | uint32_t(p[3]) << 24; };
  const auto u16 = [](const uint8_t *p) { return uint32_t(p[0]) | uint32_t(p[1]) << 8; };
  size_t best = 0, cur = 0;
  bool in_block = false, hw = false;
  const uint8_t *d = raw.data();
  size_t len = raw.size();
  while (len >= 8) {
    const uint32_t type = u32(d), tl = u32(d + 4);
    d += 8;
    len -= 8;
    if (len < tl) break;
    if (type == IWX_UCODE_TLV_PNVM_SKU) {
      if (in_block && hw) best = std::max(best, cur);
      in_block = true;
      hw = false;
      cur = 0;
    } else if (in_block && type == IWX_UCODE_TLV_HW_TYPE && tl >= 4) {
      hw = hw || (u16(d) == mac && u16(d + 2) == rf);
    } else if (in_block && type == IWX_UCODE_TLV_SEC_RT && tl >= 4 && u32(d) != 0xddddeeee) {
      cur += tl - 4;
    }
    const size_t step = roundup(tl, 4);
    if (step > len) break;
    d += step;
    len -= step;
  }
  if (in_block && hw) best = std::max(best, cur);
  return best;
}
} // namespace

bool IwxDevice::load_firmware(std::string &error) {
  if (!prepare_card_hw()) {
    error = "card not ready before firmware load";
    return false;
  }
  wr(IWX_CSR_INT, 0xffffffffu);
  mask_interrupts();
  wr(IWX_CSR_UCODE_DRV_GP1_CLR, IWX_CSR_UCODE_SW_BIT_RFKILL);
  wr(IWX_CSR_UCODE_DRV_GP1_CLR, IWX_CSR_UCODE_DRV_GP1_BIT_CMD_BLOCKED);
  wr(IWX_CSR_INT, ~0u);

  /* iwx_nic_init */
  if (!apm_init()) {
    error = "APM init failed";
    return false;
  }
  /* Not on the AX210 family: OpenBSD's AX210 support (commit 4735940a10,
   * tested on AX210 hardware) stopped calling iwx_nic_config there. The
   * MAC/PHY step and radio type it writes into CSR_HW_IF_CONFIG_REG follow
   * the 22000 layout; on AX210-family cards the firmware asserted at
   * NVM_ACCESS_COMPLETE (issue #7). */
  if (!gen3()) nic_config();
  _proxy.write8(IWX_CSR_INT_COALESCING, IWX_HOST_INT_TIMEOUT_DEF);
  setb(IWX_CSR_MAC_SHADOW_REG_CTRL, 0x800fffff);

  /* Firmware sections into DMA memory: LMAC, separator, UMAC, separator,
   * paging (iwx_init_fw_sec). The 22000 family finds them through the
   * context info, the AX210 family through the peripheral scratch. */
  iwx_context_info *ci = nullptr;
  iwx_prph_scratch *scratch = nullptr;
  iwx_context_info_dram *dram = nullptr;
  if (gen3()) {
    _prph_scratch = _dma.alloc(sizeof(iwx_prph_scratch), 4096);
    _prph_info = _dma.alloc_page();
    if (!_prph_scratch || !_prph_info) {
      error = "out of DMA memory for the peripheral scratch";
      return false;
    }
    scratch = reinterpret_cast<iwx_prph_scratch *>(_prph_scratch.va);
    std::memset(scratch, 0, sizeof(*scratch));
    dram = &scratch->dram;
  } else {
    ci = reinterpret_cast<iwx_context_info *>(_ctxt_info.va);
    std::memset(ci, 0, sizeof(*ci));
    dram = &ci->dram;
  }
  const auto &secs = _fw.regular;
  const auto count_until_sep = [&](size_t start) {
    size_t n = 0;
    while (start < secs.size() && secs[start].devoff != IWX_CPU1_CPU2_SEPARATOR_SECTION &&
           secs[start].devoff != IWX_PAGING_SEPARATOR_SECTION) {
      start++;
      n++;
    }
    return n;
  };
  const size_t lmac = count_until_sep(0);
  const size_t umac = count_until_sep(lmac + 1);
  const size_t paging = count_until_sep(lmac + umac + 2);
  if (lmac > nitems(dram->lmac_img) || umac > nitems(dram->umac_img) ||
      paging > nitems(dram->virtual_img)) {
    error = "firmware has more sections than the context info holds";
    return false;
  }
  const auto place = [&](const FwSection &sec, uint64_t &slot) {
    DmaBuf b = _dma.alloc(sec.len, 4096);
    if (!b) return false;
    std::memcpy(b.va, sec.data, sec.len);
    slot = htole64(b.pa);
    _fw_sections.push_back(b);
    return true;
  };
  bool placed = true;
  for (size_t i = 0; placed && i < lmac; i++) placed = place(secs[i], dram->lmac_img[i]);
  for (size_t i = 0; placed && i < umac; i++) placed = place(secs[lmac + 1 + i], dram->umac_img[i]);
  for (size_t i = 0; placed && i < paging; i++)
    placed = place(secs[lmac + umac + 2 + i], dram->virtual_img[i]);
  if (gen3() && placed) {
    if (!_fw.iml || !_fw.iml_len) {
      error = "the AX210-family firmware has no image loader (IML)";
      return false;
    }
    _iml_buf = _dma.alloc(_fw.iml_len, 4096);
    placed = static_cast<bool>(_iml_buf);
    if (placed) std::memcpy(_iml_buf.va, _fw.iml, _fw.iml_len);
  }
  if (!placed) {
    error = "out of DMA memory for the firmware image";
    return false;
  }
  /* The PNVM section is chosen after ALIVE (by the SKU the firmware reports),
   * but its buffer has to come from the pool before trim() hands the rest
   * back: allocated afterwards it never fit ("PNVM: out of DMA memory"), and
   * the firmware asserted at NVM_ACCESS_COMPLETE (issues #2, #7, #8). */
  if (gen3() && (_fw.pnvm || !_card.pnvm.empty())) {
    const uint8_t *pnvm_data = _fw.pnvm;
    size_t pnvm_len = _fw.pnvm_len;
    if (!pnvm_data && !_card.pnvm.empty()) {
      std::string path = _opt.firmware_dir, err;
      if (!path.empty() && path.back() != '\\' && path.back() != '/') path += '\\';
      if (!plat_read_file(path + _card.pnvm, _pnvm_raw, err)) {
        _log("PNVM: " + err);
        _pnvm_raw.clear();
      } else {
        pnvm_data = _pnvm_raw.data();
        pnvm_len = _pnvm_raw.size();
      }
    }
    if (pnvm_data && pnvm_len) {
      if (_fw.has_capa(IWX_UCODE_TLV_CAPA_FRAGMENTED_PNVM_IMG)) {
        const auto chunks = pnvm_max_chunks(pnvm_data, pnvm_len, cards::mac_type(_hw_rev),
                                            cards::rf_type(_hw_rf_id));
        if (!chunks.empty()) {
          _pnvm_desc = _dma.alloc(sizeof(iwx_prph_scratch_mem_desc_addr_array), 4096);
          _pnvm_chunks.clear();
          _pnvm_chunks.reserve(chunks.size());
          bool ok = static_cast<bool>(_pnvm_desc);
          for (size_t sz : chunks) {
            DmaBuf b = _dma.alloc(sz, 4096);
            ok = ok && static_cast<bool>(b);
            _pnvm_chunks.push_back(b);
          }
          if (!ok) {
            error = "out of DMA memory for the fragmented platform NVM (PNVM)";
            return false;
          }
        }
      } else if (const size_t max_section = pnvm_max_section(_pnvm_raw, cards::mac_type(_hw_rev),
                                                             cards::rf_type(_hw_rf_id))) {
        /* Only this card's largest section (at most 4 pages), not the file. */
        _pnvm_buf = _dma.alloc(std::max(max_section, kPnvmPagesMax * DmaPool::kPageBytes), 4096);
        if (!_pnvm_buf) {
          error = "out of DMA memory for the platform NVM (PNVM)";
          return false;
        }
      }
    }
  }
  _dma.trim();
  _log("DMA: " + std::to_string(_dma.pages_used()) + " pages in use, the rest returned");
  _log("firmware " + _fw.version + ": " + std::to_string(lmac) + " LMAC, " +
       std::to_string(umac) + " UMAC, " + std::to_string(paging) + " paging sections");

  if (gen3()) {
    /* iwx_ctxt_info_gen3_init */
    auto &ctrl = scratch->ctrl_cfg;
    ctrl.version.version = 0;
    ctrl.version.mac_id = htole16(static_cast<uint16_t>(rd(IWX_CSR_HW_REV)));
    ctrl.version.size = htole16(sizeof(*scratch) / 4);
    const uint32_t rb_flag =
        _rx_buf_bytes == 8192 ? (IWX_PRPH_SCRATCH_RB_SIZE_4K | IWX_PRPH_SCRATCH_RB_SIZE_EXT_8K)
                              : IWX_PRPH_SCRATCH_RB_SIZE_4K;
    uint32_t control_flags = rb_flag | IWX_PRPH_SCRATCH_MTR_MODE |
                             (uint32_t(IWX_PRPH_MTR_FORMAT_256B) & IWX_PRPH_SCRATCH_MTR_FORMAT);
    if (_card.imr) control_flags |= kPrphScratchImrDebugEn;
    ctrl.control.control_flags = htole32(control_flags);
    ctrl.rbd_cfg.free_rbd_addr = htole64(_rx_free.pa);
    auto *g3 = reinterpret_cast<iwx_context_info_gen3 *>(_ctxt_info.va);
    std::memset(g3, 0, sizeof(*g3));
    g3->prph_info_base_addr = htole64(_prph_info.pa);
    g3->prph_scratch_base_addr = htole64(_prph_scratch.pa);
    g3->prph_scratch_size = htole32(sizeof(*scratch));
    g3->cr_head_idx_arr_base_addr = htole64(_rx_stat.pa);
    g3->tr_tail_idx_arr_base_addr = htole64(_prph_info.pa + DmaPool::kPageBytes / 2);
    g3->cr_tail_idx_arr_base_addr = htole64(_prph_info.pa + 3 * DmaPool::kPageBytes / 4);
    g3->mtr_base_addr = htole64(_cmdq.desc.pa);
    g3->mcr_base_addr = htole64(_rx_used.pa);
    g3->mtr_size = htole16(static_cast<uint16_t>(IWX_TFD_QUEUE_CB_SIZE(IWX_CMD_QUEUE_SIZE_GEN3)));
    g3->mcr_size = htole16(static_cast<uint16_t>(IWX_RX_QUEUE_CB_SIZE(IWX_RX_MQ_RING_COUNT)));
  } else {
    ci->version.version = 0;
    ci->version.mac_id = htole16(static_cast<uint16_t>(rd(IWX_CSR_HW_REV)));
    ci->version.size = htole16(sizeof(*ci) / 4);
    const uint32_t rb_sz =
        _rx_buf_bytes == 8192 ? IWX_CTXT_INFO_RB_SIZE_8K : IWX_CTXT_INFO_RB_SIZE_4K;
    ci->control.control_flags =
        htole32(IWX_CTXT_INFO_TFD_FORMAT_LONG |
                (IWX_RX_QUEUE_CB_SIZE(IWX_MQ_RX_TABLE_SIZE) << IWX_CTXT_INFO_RB_CB_SIZE_POS) |
                (rb_sz << IWX_CTXT_INFO_RB_SIZE_POS));
    ci->rbd_cfg.free_rbd_addr = htole64(_rx_free.pa);
    ci->rbd_cfg.used_rbd_addr = htole64(_rx_used.pa);
    ci->rbd_cfg.status_wr_ptr = htole64(_rx_stat.pa);
    ci->hcmd_cfg.cmd_queue_addr = htole64(_cmdq.desc.pa);
    ci->hcmd_cfg.cmd_queue_size = static_cast<uint8_t>(IWX_TFD_QUEUE_CB_SIZE(IWX_CMD_QUEUE_SIZE));
  }

  /* From here the card may write into our memory: arm the stop the proxy
   * replays if this process dies (iwx_disable_rx_dma + stop master). */
  {
    std::vector<RegOp> close_ops =
        bz() ? std::vector<RegOp>{{IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_BUS_MASTER_DISABLE_REQ, 2},
                                  {IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_SW_RESET, 2}}
             : std::vector<RegOp>{{IWX_CSR_RESET, IWX_CSR_RESET_REG_FLAG_STOP_MASTER, 2},
                                  {IWX_CSR_RESET, IWX_CSR_RESET_REG_FLAG_SW_RESET, 2}};
    if (!_proxy.set_close_ops(close_ops)) {
      error = "could not arm the DMA stop the driver replays on exit; refusing to start DMA";
      return false;
    }
  }

  _alive_seen = _alive_ok = false;
  if (gen3()) {
    wr(IWX_CSR_CTXT_INFO_ADDR, static_cast<uint32_t>(_ctxt_info.pa));
    wr(IWX_CSR_CTXT_INFO_ADDR + 4, static_cast<uint32_t>(_ctxt_info.pa >> 32));
    wr(IWX_CSR_IML_DATA_ADDR, static_cast<uint32_t>(_iml_buf.pa));
    wr(IWX_CSR_IML_DATA_ADDR + 4, static_cast<uint32_t>(_iml_buf.pa >> 32));
    wr(IWX_CSR_IML_SIZE_ADDR, static_cast<uint32_t>(_fw.iml_len));
    setb(IWX_CSR_CTXT_INFO_BOOT_CTRL, IWX_CSR_AUTO_FUNC_BOOT_ENA);
  } else {
    wr(IWX_CSR_CTXT_INFO_BA, static_cast<uint32_t>(_ctxt_info.pa));
    wr(IWX_CSR_CTXT_INFO_BA + 4, static_cast<uint32_t>(_ctxt_info.pa >> 32));
  }
  set_ltr();
  if (bz()) {
    wr(IWX_CSR_FUNC_SCRATCH, IWX_CSR_FUNC_SCRATCH_INIT_VALUE);
    setb(IWX_CSR_GP_CNTRL, IWX_CSR_GP_CNTRL_REG_FLAG_ROM_START);
  } else {
    if (!nic_lock()) {
      error = "MAC access failed before the firmware kick";
      return false;
    }
    write_umac_prph(IWX_UREG_CPU_INIT_RUN, 1);
    nic_unlock();
  }

  /* The ALIVE cause latches in CSR_INT; the firmware has then set up the
   * receive engine, so hand it the free buffers (iwx_intr's ALIVE branch).
   * On Bz also check CSR_MSIX_HW_INT_CAUSES_AD in case silicon routes causes
   * there without PCI MSI-X (see docs/BE200.md). */
  {
    const uint64_t end = now_us() + 1000000;
    bool alive_cause = false;
    while (now_us() < end) {
      const uint32_t cause = rd(IWX_CSR_INT);
      if (cause != 0xffffffffu && (cause & IWX_CSR_INT_BIT_ALIVE)) {
        wr(IWX_CSR_INT, cause);
        alive_cause = true;
        break;
      }
      if (cause != 0xffffffffu && (cause & (IWX_CSR_INT_BIT_SW_ERR | IWX_CSR_INT_BIT_HW_ERR))) {
        wr(IWX_CSR_INT, cause);
        break;
      }
      if (bz()) {
        const uint32_t hw_cause = rd(IWX_CSR_MSIX_HW_INT_CAUSES_AD);
        if (hw_cause != 0xffffffffu && (hw_cause & IWX_MSIX_HW_INT_CAUSES_REG_ALIVE)) {
          wr(IWX_CSR_MSIX_HW_INT_CAUSES_AD, hw_cause);
          alive_cause = true;
          break;
        }
        if (hw_cause != 0xffffffffu &&
            (hw_cause & (IWX_MSIX_HW_INT_CAUSES_REG_SW_ERR_BZ | IWX_MSIX_HW_INT_CAUSES_REG_HW_ERR))) {
          wr(IWX_CSR_MSIX_HW_INT_CAUSES_AD, hw_cause);
          break;
        }
      }
      delay_us(1000);
    }
    if (!alive_cause) {
      if (nic_lock()) {
        _log("SecBoot CPU1 " + hex(read_umac_prph(IWX_UMAG_SB_CPU_1_STATUS)) + " CPU2 " +
             hex(read_umac_prph(IWX_UMAG_SB_CPU_2_STATUS)) + " UMAC PC " +
             hex(read_umac_prph(IWX_UREG_UMAC_CURRENT_PC)) + " LMAC PC " +
             hex(read_umac_prph(IWX_UREG_LMAC1_CURRENT_PC)));
        nic_unlock();
      }
      error = "the firmware did not come alive";
      return false;
    }
    for (unsigned i = 0; i < IWX_RX_MQ_RING_COUNT; i++) post_rx_buf(i);
    ring_rx_doorbell(8);
  }
  if (!wait_for([&] { return _alive_seen; }, 1000)) {
    error = "ALIVE interrupt seen but no ALIVE notification arrived";
    return false;
  }
  if (!_alive_ok) {
    error = "the firmware reported a failed ALIVE";
    return false;
  }
  _log("firmware alive");
  if (gen3() && !load_pnvm()) {
    error = "the firmware did not take its platform NVM (PNVM)";
    return false;
  }
  return true;
}

/* iwx_load_pnvm + iwx_read_pnvm + iwx_pnvm_handle_section: the platform NVM
 * section for this SKU and MAC/radio (from embedded TLV 74 or iwlwifi-*.pnvm)
 * goes to the firmware through the peripheral scratch (flat buffer on AX210,
 * or descriptor pointer array when FRAGMENTED_PNVM_IMG is set); then the
 * doorbell, and the firmware answers PNVM_INIT_COMPLETE. */
bool IwxDevice::load_pnvm() {
  if (!_sku_id[0] && !_sku_id[1] && !_sku_id[2]) return true; /* nothing to do */
  const uint8_t *pnvm_data = (_fw.pnvm && _fw.pnvm_len) ? _fw.pnvm : _pnvm_raw.data();
  const size_t pnvm_len = (_fw.pnvm && _fw.pnvm_len) ? _fw.pnvm_len : _pnvm_raw.size();
  std::vector<std::vector<uint8_t>> chunks;
  if (pnvm_data && pnvm_len) {
    const uint8_t *data = pnvm_data;
    size_t len = pnvm_len;
    while (len >= 8 && chunks.empty()) {
      const uint32_t type = le32_at(data), tlv_len = le32_at(data + 4);
      len -= 8;
      data += 8;
      if (len < tlv_len || roundup(tlv_len, 4) > len) break;
      if (type == IWX_UCODE_TLV_PNVM_SKU && tlv_len >= 12 && le32_at(data) == _sku_id[0] &&
          le32_at(data + 4) == _sku_id[1] && le32_at(data + 8) == _sku_id[2]) {
        /* This SKU's section: the TLVs up to the next SKU. */
        const uint8_t *s = data + roundup(tlv_len, 4);
        size_t slen = len - roundup(tlv_len, 4);
        bool hw_match = false;
        std::vector<std::vector<uint8_t>> collected;
        while (slen >= 8) {
          const uint32_t st = le32_at(s), sl = le32_at(s + 4);
          slen -= 8;
          s += 8;
          if (slen < sl) break;
          if (st == IWX_UCODE_TLV_PNVM_SKU) break;
          if (st == IWX_UCODE_TLV_HW_TYPE && sl >= 4 && !hw_match)
            hw_match = le16_at(s) == cards::mac_type(_hw_rev) && le16_at(s + 2) == cards::rf_type(_hw_rf_id);
          if (st == IWX_UCODE_TLV_SEC_RT && sl >= 4 && le32_at(s) != 0xddddeeee)
            collected.emplace_back(s + 4, s + sl);
          if (roundup(sl, 4) > slen) break;
          slen -= roundup(sl, 4);
          s += roundup(sl, 4);
        }
        if (hw_match && !collected.empty()) chunks = std::move(collected);
        else _log("PNVM: this SKU's section is for another MAC/radio");
      }
      data += roundup(tlv_len, 4);
      len -= roundup(tlv_len, 4);
    }
  }
  if (!chunks.empty()) {
    if (_fw.has_capa(IWX_UCODE_TLV_CAPA_FRAGMENTED_PNVM_IMG)) {
      bool ok = static_cast<bool>(_pnvm_desc) && chunks.size() <= _pnvm_chunks.size() &&
                chunks.size() <= IWX_IPC_DRAM_MAP_ENTRY_NUM_MAX;
      size_t total = 0;
      for (size_t i = 0; ok && i < chunks.size(); i++) {
        ok = _pnvm_chunks[i] && chunks[i].size() <= _pnvm_chunks[i].size;
        total += chunks[i].size();
      }
      if (!ok) {
        _log("PNVM: no fragmented buffer for " + std::to_string(chunks.size()) + " chunks");
      } else {
        auto *arr = reinterpret_cast<iwx_prph_scratch_mem_desc_addr_array *>(_pnvm_desc.va);
        std::memset(arr, 0, sizeof(*arr));
        for (size_t i = 0; i < chunks.size(); i++) {
          std::memcpy(_pnvm_chunks[i].va, chunks[i].data(), chunks[i].size());
          arr->mem_descs[i] = htole64(_pnvm_chunks[i].pa);
        }
        auto &ctrl = reinterpret_cast<iwx_prph_scratch *>(_prph_scratch.va)->ctrl_cfg;
        ctrl.pnvm_cfg.pnvm_base_addr = htole64(_pnvm_desc.pa);
        ctrl.pnvm_cfg.pnvm_size = htole32(static_cast<uint32_t>(total));
        _log("PNVM: " + std::to_string(total) + " bytes in " + std::to_string(chunks.size()) +
             " fragmented chunks for this SKU");
      }
    } else {
      std::vector<uint8_t> section;
      for (const auto &c : chunks) section.insert(section.end(), c.begin(), c.end());
      if (!_pnvm_buf || section.size() > _pnvm_buf.size) {
        _log("PNVM: no buffer for " + std::to_string(section.size()) + " bytes");
      } else {
        std::memcpy(_pnvm_buf.va, section.data(), section.size());
        auto &ctrl = reinterpret_cast<iwx_prph_scratch *>(_prph_scratch.va)->ctrl_cfg;
        ctrl.pnvm_cfg.pnvm_base_addr = htole64(_pnvm_buf.pa);
        ctrl.pnvm_cfg.pnvm_size = htole32(static_cast<uint32_t>(section.size()));
        _log("PNVM: " + std::to_string(section.size()) + " bytes for this SKU");
      }
    }
  } else {
    _log("PNVM: none for this SKU; the firmware goes on without it");
  }
  _pnvm_raw.clear();
  _pnvm_done = false;
  if (nic_lock()) {
    write_umac_prph(IWX_UREG_DOORBELL_TO_ISR6, IWX_UREG_DOORBELL_TO_ISR6_PNVM);
    nic_unlock();
  }
  if (!wait_for([&] { return _pnvm_done; }, 2000)) {
    _log("PNVM: no PNVM_INIT_COMPLETE from the firmware");
    return false;
  }
  return true;
}

/* iwx_run_init_mvm_ucode(readnvm = 1) followed by the parts of iwx_init_hw
 * a monitor needs. */
bool IwxDevice::run_init_sequence(std::string &error) {
  _use_mld = bz() && _fw.has_capa(IWX_UCODE_TLV_CAPA_MLD_API_SUPPORT);
  if (_use_mld) _log("firmware MLD API enabled (experimental)");
  iwx_init_extended_cfg_cmd init_cfg{};
  init_cfg.init_flags = htole32(IWX_INIT_NVM);
  _init_complete = false;
  /* What the firmware sends while it initialises goes to the log, so a card
   * that never answers INIT_COMPLETE can be told apart (issue #2). */
  _trace_packets = 24;
  if (send_cmd(IWX_WIDE_ID(IWX_SYSTEM_GROUP, IWX_INIT_EXTENDED_CFG_CMD), &init_cfg,
               sizeof(init_cfg), false, nullptr)) {
    error = "INIT_EXTENDED_CFG failed";
    return false;
  }
  iwx_nvm_access_complete_cmd nvm_complete{};
  if (send_cmd(IWX_WIDE_ID(IWX_REGULATORY_AND_NVM_GROUP, IWX_NVM_ACCESS_COMPLETE),
               &nvm_complete, sizeof(nvm_complete), false, nullptr)) {
    error = "NVM_ACCESS_COMPLETE failed";
    return false;
  }
  const bool init_done = wait_for([&] { return _init_complete; }, 5000);
  _trace_packets = 0;
  if (!init_done) {
    error = "no INIT_COMPLETE from the firmware";
    return false;
  }
  if (int err = nvm_get()) {
    error = "reading the NVM failed (" + std::to_string(err) + ")";
    return false;
  }

  if (!nic_lock()) {
    error = "MAC access failed after init";
    return false;
  }
  int err = 0;
  {
    iwx_tx_ant_cfg_cmd ant{};
    ant.valid = htole32(valid_tx_ant());
    err = send_cmd(IWX_TX_ANT_CONFIGURATION_CMD, &ant, sizeof(ant), false, nullptr);
  }
  if (!err) {
    /* Arbitration with the card's Bluetooth half: Wi-Fi first, as itlwm,
     * unless --bt-coex asks for another mode. Windows sends the AirDrop
     * beacon that wakes Apple devices through that Bluetooth half, and Wi-Fi
     * first can starve it while AWDL listens (mode 1 found them in seconds on
     * an AX200 where Wi-Fi first often never did). */
    iwx_bt_coex_cmd bt{};
    const uint32_t mode = _opt.bt_coex >= IWX_BT_COEX_NW && _opt.bt_coex <= IWX_BT_COEX_WIFI
                              ? _opt.bt_coex
                              : uint32_t(IWX_BT_COEX_WIFI);
    bt.mode = htole32(mode);
    err = send_cmd(IWX_BT_CONFIG, &bt, sizeof(bt), false, nullptr);
    if (!err)
      _log(std::string("bluetooth coexistence: mode ") + std::to_string(mode) +
           (mode == IWX_BT_COEX_NW ? " (network)" : mode == IWX_BT_COEX_BT ? " (Bluetooth first)" : " (Wi-Fi first)"));
  }
  if (!err) {
    /* iwx_send_soc_conf with the card's transport parameters (cards.h):
     * discrete cards say so (VER_1); integrated ones give the LTR delay and
     * low-latency crystal (VER_2) and their crystal latency. */
    iwx_soc_configuration_cmd soc{};
    uint32_t flags = 0;
    if (!_integrated) {
      flags = IWX_SOC_CONFIG_CMD_FLAGS_DISCRETE;
      if (bz() && _card.low_latency_xtal) flags |= IWX_SOC_CONFIG_CMD_FLAGS_LOW_LATENCY;
    } else {
      flags = _card.ltr_delay & IWX_SOC_FLAGS_LTR_APPLY_DELAY_MASK;
      const uint8_t scan_ver = cmd_version(IWX_LONG_GROUP, IWX_SCAN_REQ_UMAC);
      if (scan_ver != IWX_FW_CMD_VER_UNKNOWN && scan_ver >= 2 && _card.low_latency_xtal)
        flags |= IWX_SOC_CONFIG_CMD_FLAGS_LOW_LATENCY;
    }
    soc.flags = htole32(flags);
    soc.latency = htole32(_card.xtal_latency);
    err = send_cmd(iwx_cmd_id(IWX_SOC_CONFIGURATION_CMD, IWX_SYSTEM_GROUP, 0), &soc,
                   sizeof(soc), false, nullptr);
  }
  if (!err && _fw.has_capa(IWX_UCODE_TLV_CAPA_DQA_SUPPORT)) {
    iwx_dqa_enable_cmd dqa{};
    dqa.cmd_queue = htole32(IWX_DQA_CMD_QUEUE);
    err = send_cmd(iwx_cmd_id(IWX_DQA_ENABLE_CMD, IWX_DATA_PATH_GROUP, 0), &dqa, sizeof(dqa),
                   false, nullptr);
  }
  if (!err) {
    /* Monitor: no power save (iwx_power_update_device). */
    iwx_device_power_cmd power{};
    err = send_cmd(IWX_POWER_TABLE_CMD, &power, sizeof(power), false, nullptr);
  }
  if (!err && _lar_enabled) err = update_mcc("ZZ", -1, nullptr);
  nic_unlock();
  if (!err && _opt.country != "ZZ" && !set_country(_opt.country))
    _log("the firmware did not take country " + _opt.country);
  if (err) {
    error = "firmware init commands failed (" + std::to_string(err) + ")";
    return false;
  }
  return true;
}
