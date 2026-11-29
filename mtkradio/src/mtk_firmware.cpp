// SPDX-License-Identifier: GPL-2.0-only
#include "mtk_dev.h"
#include "mtk_internal.h"
#include "mtk_platform.h"

#include <algorithm>
#include <cstring>
#include <fstream>

namespace mtk {
namespace {
bool read_file_bytes(const std::string &path, std::vector<uint8_t> &out, std::string &error) {
  std::ifstream f(path, std::ios::binary | std::ios::ate);
  if (!f) {
    error = "cannot open firmware file: " + path;
    return false;
  }
  const auto sz = f.tellg();
  if (sz <= 0) {
    error = "empty firmware file: " + path;
    return false;
  }
  out.resize(static_cast<size_t>(sz));
  f.seekg(0);
  if (!f.read(reinterpret_cast<char *>(out.data()), sz)) {
    error = "failed reading firmware file: " + path;
    return false;
  }
  return true;
}
} // namespace

/* --------------------------------------------------------------------------
 * Connac2 MCU Messaging
 * -------------------------------------------------------------------------- */
bool MtkDevice::mcu_wait_response(uint8_t seq, std::vector<uint8_t> &out, unsigned timeout_ms) {
  const uint64_t deadline = plat::now_ms() + timeout_ms;
  std::vector<uint8_t> pkt;
  do {
    if (_stopping && _stopping()) return false;
    /* MCU responses arrive on RX Ring 0 before FW runs, and on RX Ring 4 after FW runs. */
    if (rx_ring_pop(_rx_mcu, pkt) || rx_ring_pop(_rx_mcu_wa, pkt)) {
      if (pkt.size() >= sizeof(MtkMcuRxd) - 4) {
        const auto *rxd = reinterpret_cast<const MtkMcuRxd *>(pkt.data());
        const uint32_t pkt_type = field_get(MT_RXD0_PKT_TYPE, rxd->rxd[0]);
        const uint32_t pkt_flag = field_get(MT_RXD0_PKT_FLAG, rxd->rxd[0]);
        /* PKT_TYPE_RX_EVENT with pkt_flag == 1 is an 802.11 frame (NORMAL_MCU), not an MCU reply. */
        if (pkt_type == PKT_TYPE_RX_EVENT && pkt_flag != 0x1 && rxd->seq == seq) {
          out = std::move(pkt);
          return true;
        }
      }
      /* The MCU/mgmt ring also carries 802.11 frames. In particular, a scan
       * can hear a beacon while waiting for the channel switch reply (#54).
       * Keep frames in arrival order for poll(); do not run callbacks inside
       * an MCU command. Bound memory and record the channel before it changes. */
      RxFrame frame;
      if (parse_rx_packet(pkt.data(), pkt.size(), frame)) {
        constexpr size_t kDeferredRxLimit = 64;
        if (_deferred_rx.size() == kDeferredRxLimit) _deferred_rx.pop_front();
        std::vector<uint8_t> bytes(frame.data, frame.data + frame.len);
        frame.data = nullptr;
        _deferred_rx.push_back({std::move(bytes), frame});
      } else {
        handle_rx_meta(pkt.data(), pkt.size());
      }
      continue;
    }
    plat::sleep_ms(1);
  } while (plat::now_ms() < deadline);
  return false;
}

bool MtkDevice::mcu_send(uint8_t cid, uint8_t ext_cid, uint8_t set_query,
                         const void *payload, size_t len, bool wait_rsp,
                         std::vector<uint8_t> *rsp, unsigned timeout_ms) {
  if (!_dma_running) return false;
  _mcu_seq = (_mcu_seq + 1) & 0x0fu;
  if (_mcu_seq == 0) _mcu_seq = 1;
  const uint8_t seq = _mcu_seq;

  std::vector<uint8_t> msg(sizeof(MtkMcuTxd), 0);
  if (len && payload) {
    const auto *p = static_cast<const uint8_t *>(payload);
    msg.insert(msg.end(), p, p + len);
  } else if (len) {
    msg.resize(sizeof(MtkMcuTxd) + len, 0);
  }

  auto *txd = reinterpret_cast<MtkMcuTxd *>(msg.data());
  txd->txd[0] = field_prep(MT_TXD0_TX_BYTES, static_cast<uint32_t>(msg.size())) |
                field_prep(MT_TXD0_PKT_FMT, MT_TX_TYPE_CMD) |
                field_prep(MT_TXD0_Q_IDX, MT_TX_MCU_PORT_RX_Q0);
  txd->txd[1] = MT_TXD1_LONG_FORMAT | field_prep(MT_TXD1_HDR_FORMAT, MT_HDR_FORMAT_CMD);

  txd->len = static_cast<uint16_t>(msg.size() - sizeof(txd->txd));
  txd->pq_id = mcu_pq_id(MT_TX_PORT_IDX_MCU, MT_TX_MCU_PORT_RX_Q0);
  txd->pkt_type = MCU_PKT_ID;
  txd->seq = seq;
  txd->cid = cid;
  txd->ext_cid = ext_cid;
  txd->set_query = set_query;
  txd->ext_cid_ack = ext_cid ? 1 : 0;
  txd->s2d_index = MCU_S2D_H2N;

  if (!tx_ring_push(_tx_mcu, msg.data(), msg.size(), true)) return false;
  if (!wait_rsp) return true;

  std::vector<uint8_t> tmp;
  if (!mcu_wait_response(seq, tmp, timeout_ms)) return false;
  if (rsp) *rsp = std::move(tmp);
  return true;
}

bool MtkDevice::mcu_send_uni(uint16_t cid, const void *payload, size_t len,
                             bool wait_rsp, unsigned timeout_ms) {
  if (!_dma_running) return false;
  _mcu_seq = (_mcu_seq + 1) & 0x0fu;
  if (_mcu_seq == 0) _mcu_seq = 1;
  const uint8_t seq = _mcu_seq;

  std::vector<uint8_t> msg(sizeof(MtkMcuUniTxd), 0);
  if (len && payload) {
    const auto *p = static_cast<const uint8_t *>(payload);
    msg.insert(msg.end(), p, p + len);
  } else if (len) {
    msg.resize(sizeof(MtkMcuUniTxd) + len, 0);
  }

  auto *txd = reinterpret_cast<MtkMcuUniTxd *>(msg.data());
  txd->txd[0] = field_prep(MT_TXD0_TX_BYTES, static_cast<uint32_t>(msg.size())) |
                field_prep(MT_TXD0_PKT_FMT, MT_TX_TYPE_CMD) |
                field_prep(MT_TXD0_Q_IDX, MT_TX_MCU_PORT_RX_Q0);
  txd->txd[1] = MT_TXD1_LONG_FORMAT | field_prep(MT_TXD1_HDR_FORMAT, MT_HDR_FORMAT_CMD);

  txd->len = static_cast<uint16_t>(msg.size() - sizeof(txd->txd));
  txd->cid = cid;
  txd->pkt_type = MCU_PKT_ID;
  txd->seq = seq;
  txd->s2d_index = MCU_S2D_H2N;
  txd->option = MCU_CMD_UNI_EXT_ACK;

  if (!tx_ring_push(_tx_mcu, msg.data(), msg.size(), true)) return false;
  if (!wait_rsp) return true;

  std::vector<uint8_t> rsp;
  return mcu_wait_response(seq, rsp, timeout_ms);
}

bool MtkDevice::mcu_send_scatter(const uint8_t *data, size_t len, std::string &error) {
  constexpr size_t kChunk = 4096;
  size_t off = 0;
  while (off < len) {
    const size_t n = std::min(kChunk, len - off);
    if (!tx_ring_push(_tx_fwdl, data + off, n, true)) {
      const uint32_t cidx = rr(_tx_fwdl.reg_base + 0x8);
      const uint32_t didx = rr(_tx_fwdl.reg_base + 0xc);
      const uint32_t glo = rr(MT_WFDMA0_GLO_CFG);
      const uint32_t misc = rr(MT_CONN_ON_MISC);
      error = "FWDL scatter TX failed at offset " + std::to_string(off) +
              " (cidx=" + std::to_string(cidx) + " didx=" + std::to_string(didx) +
              " glo=" + hex32(glo) + " misc=" + hex32(misc) + ")";
      return false;
    }
    off += n;
  }
  return true;
}

/* --------------------------------------------------------------------------
 * Firmware Download (Patch + RAM)
 * -------------------------------------------------------------------------- */
int MtkDevice::mcu_patch_sem_ctrl(bool get) {
  struct {
    uint32_t op;
  } req{get ? PATCH_SEM_GET : PATCH_SEM_RELEASE};
  std::vector<uint8_t> rsp;
  if (!mcu_send(MCU_CMD_PATCH_SEM_CONTROL, 0, MCU_Q_NA, &req, sizeof(req), true, &rsp, 3000))
    return -1;
  if (rsp.size() < sizeof(MtkMcuRxd) - 4 + 1) return -1;
  return rsp[sizeof(MtkMcuRxd) - 4];
}

bool MtkDevice::mcu_init_download(uint32_t addr, uint32_t len, uint32_t mode) {
  struct {
    uint32_t addr;
    uint32_t len;
    uint32_t mode;
  } req{addr, len, mode};
  const uint8_t cid = (addr == 0x200000u || addr == 0x900000u)
                          ? MCU_CMD_PATCH_START_REQ
                          : MCU_CMD_TARGET_ADDRESS_LEN_REQ;
  return mcu_send(cid, 0, MCU_Q_NA, &req, sizeof(req), true, nullptr, 3000);
}

bool MtkDevice::mcu_start_patch() {
  struct {
    uint8_t check_crc;
    uint8_t reserved[3];
  } req{0, {0, 0, 0}};
  std::vector<uint8_t> rsp;
  return mcu_send(MCU_CMD_PATCH_FINISH_REQ, 0, MCU_Q_NA, &req, sizeof(req), true, &rsp, 3000);
}

bool MtkDevice::mcu_start_firmware(uint32_t override_addr, uint32_t option) {
  struct {
    uint32_t option;
    uint32_t addr;
  } req{option, override_addr};
  return mcu_send(MCU_CMD_FW_START_REQ, 0, MCU_Q_NA, &req, sizeof(req), true, nullptr, 3000);
}

bool MtkDevice::load_patch(const std::string &path, std::string &error) {
  int sem = mcu_patch_sem_ctrl(true);
  if (sem == PATCH_IS_DL) {
    log("ROM patch already loaded");
    return true;
  }
  if (sem != PATCH_NOT_DL_SEM_SUCCESS) {
    error = "failed to acquire patch semaphore (status=" + std::to_string(sem) + ")";
    return false;
  }

  std::vector<uint8_t> fw;
  if (!read_file_bytes(path, fw, error)) {
    mcu_patch_sem_ctrl(false);
    return false;
  }
  if (fw.size() < sizeof(MtkPatchHdr)) {
    mcu_patch_sem_ctrl(false);
    error = "patch image too small";
    return false;
  }

  const auto *hdr = reinterpret_cast<const MtkPatchHdr *>(fw.data());
  const uint32_t n_region = bswap32(hdr->desc.n_region);
  log("loading ROM patch (" + std::to_string(n_region) + " regions, " +
      std::to_string(fw.size()) + " bytes)");

  bool ok = true;
  for (uint32_t i = 0; i < n_region; i++) {
    const auto *sec = reinterpret_cast<const MtkPatchSec *>(
        fw.data() + sizeof(MtkPatchHdr) + i * sizeof(MtkPatchSec));
    if ((bswap32(sec->type) & PATCH_SEC_TYPE_MASK) != PATCH_SEC_TYPE_INFO) {
      error = "unsupported patch section type";
      ok = false;
      break;
    }
    const uint32_t addr = bswap32(sec->addr);
    const uint32_t len = bswap32(sec->len);
    const uint32_t offs = bswap32(sec->offs);
    const uint32_t sec_info = bswap32(sec->sec_key_idx);
    if (offs + len > fw.size()) {
      error = "patch section out of bounds";
      ok = false;
      break;
    }

    uint32_t mode = DL_MODE_NEED_RSP;
    if (sec_info != PATCH_SEC_NOT_SUPPORT) {
      const uint32_t enc = field_get(PATCH_SEC_ENC_TYPE_MASK, sec_info);
      if (enc == PATCH_SEC_ENC_TYPE_AES) {
        mode |= DL_MODE_ENCRYPT |
                (field_prep(DL_MODE_KEY_IDX, sec_info & PATCH_SEC_ENC_AES_KEY_MASK) &
                 DL_MODE_KEY_IDX) |
                DL_MODE_RESET_SEC_IV;
      } else if (enc == PATCH_SEC_ENC_TYPE_SCRAMBLE) {
        mode |= DL_MODE_ENCRYPT | DL_CONFIG_ENCRY_MODE_SEL | DL_MODE_RESET_SEC_IV;
      }
    }

    if (!mcu_init_download(addr, len, mode)) {
      error = "patch init_download failed for region " + std::to_string(i);
      ok = false;
      break;
    }
    if (!mcu_send_scatter(fw.data() + offs, len, error)) {
      ok = false;
      break;
    }
  }

  if (ok && !mcu_start_patch()) {
    error = "patch start failed";
    ok = false;
  }

  const int rel = mcu_patch_sem_ctrl(false);
  if (rel != PATCH_REL_SEM_SUCCESS && ok) {
    error = "failed to release patch semaphore (status=" + std::to_string(rel) + ")";
    return false;
  }
  return ok;
}

bool MtkDevice::load_ram(const std::string &path, std::string &error) {
  std::vector<uint8_t> fw;
  if (!read_file_bytes(path, fw, error)) return false;
  if (fw.size() < sizeof(MtkFwTrailer)) {
    error = "RAM firmware too small";
    return false;
  }

  const auto *hdr = reinterpret_cast<const MtkFwTrailer *>(fw.data() + fw.size() - sizeof(MtkFwTrailer));
  const size_t regions_size = static_cast<size_t>(hdr->n_region) * sizeof(MtkFwRegion);
  if (fw.size() < sizeof(MtkFwTrailer) + regions_size) {
    error = "RAM firmware trailer invalid";
    return false;
  }

  log("loading RAM firmware (" + std::to_string(hdr->n_region) + " regions, " +
      std::to_string(fw.size()) + " bytes, ver=" + std::string(hdr->fw_ver, 10) + ")");

  size_t offset = 0;
  uint32_t override_addr = 0;
  uint32_t option = 0;

  for (uint8_t i = 0; i < hdr->n_region; i++) {
    const auto *reg = reinterpret_cast<const MtkFwRegion *>(
        reinterpret_cast<const uint8_t *>(hdr) - (hdr->n_region - i) * sizeof(MtkFwRegion));
    const uint32_t len = reg->len;
    const uint32_t addr = reg->addr;

    if (offset + len > fw.size()) {
      error = "RAM region out of bounds";
      return false;
    }
    if (!(reg->feature_set & FW_FEATURE_NON_DL)) {
      if (reg->feature_set & FW_FEATURE_OVERRIDE_ADDR) override_addr = addr;

      uint32_t mode = DL_MODE_NEED_RSP;
      if (reg->feature_set & FW_FEATURE_SET_ENCRYPT) {
        mode |= DL_MODE_ENCRYPT | DL_MODE_RESET_SEC_IV |
                field_prep(DL_MODE_KEY_IDX, field_get(FW_FEATURE_SET_KEY_IDX, reg->feature_set));
      }
      if (reg->feature_set & FW_FEATURE_ENCRY_MODE) mode |= DL_CONFIG_ENCRY_MODE_SEL;

      if (!mcu_init_download(addr, len, mode)) {
        error = "RAM init_download failed for region " + std::to_string(i);
        return false;
      }
      if (!mcu_send_scatter(fw.data() + offset, len, error)) return false;
    }
    offset += len;
  }

  if (override_addr) option |= FW_START_OVERRIDE;
  if (!mcu_start_firmware(override_addr, option)) {
    error = "RAM start_firmware failed";
    return false;
  }
  return true;
}

bool MtkDevice::load_firmware(const std::string &fw_dir, std::string &error) {
  /* Matches mt7921e_mcu_init(): write MT_TOP_LPCR_HOST_DRV_OWN (2) after wfsys_reset + dma_init. */
  wr(MT_CONN_ON_LPCTL, PCIE_LPCR_HOST_CLR_OWN);
  plat::sleep_ms(20);
  wr(MT_SWDEF_MODE, MT_SWDEF_NORMAL_MODE);
  set(MT_PCIE_MAC_PM, MT_PCIE_MAC_PM_L0S_DIS);

  /* Restart download engine only if firmware N9 is still running (skip if already in ROM state). */
  const uint32_t misc = rr(MT_CONN_ON_MISC);
  if ((misc & MT_TOP_MISC2_FW_N9_ON) != 0) {
    struct {
      uint8_t power_mode;
      uint8_t rsv[3];
    } rst_req{1, {0, 0, 0}};
    (void)mcu_send(MCU_CMD_NIC_POWER_CTRL, 0, MCU_Q_NA, &rst_req, sizeof(rst_req), false);
    if (!poll_reg(MT_CONN_ON_MISC, MT_TOP_MISC_FW_STATE, MT_TOP_MISC2_FW_PWR_ON, 1000)) {
      log("note: MT_CONN_ON_MISC=" + hex32(rr(MT_CONN_ON_MISC)) + " before patch load");
    }
  } else {
    log("ROM ready (MT_CONN_ON_MISC=" + hex32(misc) + "), skipping NIC_POWER_CTRL");
  }

  std::string patch_file = "WIFI_MT7922_patch_mcu_1_1_hdr.bin";
  std::string ram_file = "WIFI_RAM_CODE_MT7922_1.bin";
  if (_chip_id == 0x7961) {
    patch_file = "WIFI_MT7961_patch_mcu_1_2_hdr.bin";
    ram_file = "WIFI_RAM_CODE_MT7961_1.bin";
  }

  if (!load_patch(plat::path_join(fw_dir, patch_file), error)) return false;
  if (!load_ram(plat::path_join(fw_dir, ram_file), error)) return false;

  if (!poll_reg(MT_CONN_ON_MISC, MT_TOP_MISC2_FW_N9_RDY, MT_TOP_MISC2_FW_N9_RDY, 1500)) {
    error = "timeout waiting for MT_TOP_MISC2_FW_N9_RDY (MISC=" + hex32(rr(MT_CONN_ON_MISC)) + ")";
    return false;
  }

  /* If LPCTL was latched at 0x4 before FW boot, ask the newly booted RAM firmware to clear it. */
  if ((rr(MT_CONN_ON_LPCTL) & PCIE_LPCR_HOST_OWN_SYNC) != 0) {
    wr(MT_CONN_ON_LPCTL, PCIE_LPCR_HOST_CLR_OWN);
    (void)poll_reg(MT_CONN_ON_LPCTL, PCIE_LPCR_HOST_OWN_SYNC, 0, 200);
    log("post-FW CLR_OWN: LPCTL=" + hex32(rr(MT_CONN_ON_LPCTL)) +
        " MISC=" + hex32(rr(MT_CONN_ON_MISC)));
  }

  _fw_loaded = true;
  const char *chip_name =
      (_chip_id == 0x7961) ? "MT7921" : (_chip_id == 0x7920 ? "MT7920" : "MT7922");
  log(std::string(chip_name) + " firmware booted and ready!");
  return true;
}
} // namespace mtk
