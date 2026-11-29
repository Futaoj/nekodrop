// SPDX-License-Identifier: GPL-2.0-only
#include "mtk_dev.h"
#include "mtk_internal.h"
#include "mtk_platform.h"

#include <algorithm>
#include <cstring>

namespace mtk {
namespace {
/* Compute center channel for 40/80 MHz 5 GHz channels (standard 802.11 blocks). */
uint8_t center_channel_for(uint8_t ch, unsigned width_mhz) {
  if (width_mhz <= 20 || ch <= 14) return ch;
  if (width_mhz == 40) {
    if (ch >= 36 && ch <= 144) return static_cast<uint8_t>(((ch - 36) / 8) * 8 + 38);
    if (ch == 149 || ch == 153) return 151;
    if (ch == 157 || ch == 161) return 159;
    return ch;
  }
  /* 80 MHz */
  if (ch >= 36 && ch <= 48) return 42;
  if (ch >= 52 && ch <= 64) return 58;
  if (ch >= 100 && ch <= 112) return 106;
  if (ch >= 116 && ch <= 128) return 122;
  if (ch >= 132 && ch <= 144) return 138;
  if (ch >= 149 && ch <= 161) return 155;
  return ch;
}
} // namespace

/* --------------------------------------------------------------------------
 * MAC Init, Monitor/AWDL Setup & Channel Switching
 * -------------------------------------------------------------------------- */
bool MtkDevice::mcu_set_eeprom() {
  struct {
    uint8_t buffer_mode;
    uint8_t format;
    uint16_t len;
  } req{0 /* EE_MODE_EFUSE */, 0 /* EE_FORMAT_WHOLE */, 0};
  return mcu_send(MCU_CMD_EXT_CID, MCU_EXT_CMD_EFUSE_BUFFER_MODE, MCU_Q_SET, &req, sizeof(req),
                  true);
}

bool MtkDevice::mac_init(std::string &error) {
  if (!mcu_set_eeprom()) {
    error = "MCU EFUSE_BUFFER_MODE failed";
    return false;
  }

  /* Enable Band 0 MAC engine (mt76_connac_mcu_set_mac_enable). */
  struct {
    uint8_t enable;
    uint8_t band;
    uint8_t rsv[2];
  } mac_req{1, 0, {0, 0}};
  if (!mcu_send(MCU_CMD_EXT_CID, MCU_EXT_CMD_MAC_INIT_CTRL, MCU_Q_SET, &mac_req, sizeof(mac_req),
                true)) {
    error = "MCU MAC_INIT_CTRL failed";
    return false;
  }

  /* Populate regulatory channel domain in firmware (mt76_connac_mcu_set_channel_domain). */
  {
    static constexpr uint8_t k2gChans[] = {1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13};
    static constexpr uint8_t k5gChans[] = {36,  40,  44,  48,  52,  56,  60,  64,  100, 104, 108,
                                           112, 116, 120, 124, 128, 132, 136, 140, 144, 149, 153,
                                           157, 161, 165};
#pragma pack(push, 1)
    struct ChanDomainHdr {
      uint8_t alpha2[4];
      uint8_t bw_2g;
      uint8_t bw_5g;
      uint8_t bw_6g;
      uint8_t pad;
      uint8_t n_2ch;
      uint8_t n_5ch;
      uint8_t n_6ch;
      uint8_t pad2;
    };
    struct ChanEntry {
      uint16_t hw_value;
      uint16_t pad;
      uint32_t flags;
    };
#pragma pack(pop)
    std::vector<uint8_t> dom(sizeof(ChanDomainHdr) +
                             (sizeof(k2gChans) + sizeof(k5gChans)) * sizeof(ChanEntry),
                             0);
    auto *hdr = reinterpret_cast<ChanDomainHdr *>(dom.data());
    hdr->alpha2[0] = static_cast<uint8_t>(_country.size() >= 2 ? _country[0] : 'U');
    hdr->alpha2[1] = static_cast<uint8_t>(_country.size() >= 2 ? _country[1] : 'S');
    hdr->bw_2g = 0; /* BW_20_40M */
    hdr->bw_5g = (_chip_id == 0x7961) ? 2 : 3; /* MT7921: 80 MHz max; MT7922: 160 MHz */
    hdr->bw_6g = (_chip_id == 0x7961) ? 0 : 3;
    hdr->n_2ch = static_cast<uint8_t>(sizeof(k2gChans));
    hdr->n_5ch = static_cast<uint8_t>(sizeof(k5gChans));
    hdr->n_6ch = 0;
    auto *entries = reinterpret_cast<ChanEntry *>(dom.data() + sizeof(ChanDomainHdr));
    size_t idx = 0;
    for (uint8_t c : k2gChans) {
      entries[idx++] = ChanEntry{c, 0, 0};
    }
    for (uint8_t c : k5gChans) {
      entries[idx++] = ChanEntry{c, 0, 0};
    }
    (void)mcu_send(MCU_CE_CMD_SET_CHAN_DOMAIN, 0, MCU_Q_SET, dom.data(), dom.size(), false);
  }

  /* MAX_RX_LEN fields are in 8-byte units (1536 * 8 = 12,288 B, matching Linux mt7921);
   * host RX DMA buffers are 4 KiB pages (DmaPool32::kPageBytes). */
  rmw(MT_MDP_DCR1, MT_MDP_DCR1_MAX_RX_LEN, field_prep(MT_MDP_DCR1_MAX_RX_LEN, 1536));
  /* Explicitly disable hardware de-AMSDU and Ethernet header translation for raw 802.11 frames. */
  clear(MT_MDP_DCR0, MT_MDP_DCR0_DAMSDU_EN | MT_MDP_DCR0_RX_HDR_TRANS_EN);

  /* Band 0 WF_DMA RX config (mt792x_mac_init_band). */
  rmw(MT_DMA_DCR0_BAND0, MT_DMA_DCR0_MAX_RX_LEN, field_prep(MT_DMA_DCR0_MAX_RX_LEN, 1536));
  clear(MT_DMA_DCR0_BAND0, MT_DMA_DCR0_RXD_G5_EN);
  /* Enable MIB TX/RX airtime counters (0x820ed004 bits 8,9). */
  set(0x820ed004u, bit(8) | bit(9));

  clear(MT_ARB_SCR_BAND0, MT_ARB_SCR_TX_DISABLE | MT_ARB_SCR_RX_DISABLE);

  /* Accept AWDL Action frames & Data frames; drop FCS errors and noisy control frames. */
  const uint32_t rfcr = MT_WF_RFCR_DROP_FCSFAIL | MT_WF_RFCR_DROP_VERSION |
                        MT_WF_RFCR_DROP_CTS | MT_WF_RFCR_DROP_RTS |
                        MT_WF_RFCR_DROP_CTL_RSV | MT_WF_RFCR_DROP_NDPA |
                        MT_WF_RFCR_DROP_UNWANTED_CTL;
  wr(MT_WF_RFCR_BAND0, rfcr);
  wr(MT_WF_RFCR1_BAND0, MT_WF_RFCR1_DROP_ACK | MT_WF_RFCR1_DROP_BF_POLL |
                            MT_WF_RFCR1_DROP_BA | MT_WF_RFCR1_DROP_CFEND |
                            MT_WF_RFCR1_DROP_CFACK);
  return true;
}

bool MtkDevice::hard_reset(std::string &error) {
  if (!probe(error)) return false;
  if (is_mt7925()) return mt7925_hard_reset(error);
  log("issuing CBTOP RGU whole-path Wi-Fi subsystem reset...");
  uint32_t v = l1_rr(MT_CBTOP_RGU_WF_SUBSYS_RST);
  l1_wr(MT_CBTOP_RGU_WF_SUBSYS_RST, v | MT_CBTOP_RGU_WF_SUBSYS_RST_WF_WHOLE_PATH);
  plat::sleep_ms(20);
  l1_wr(MT_CBTOP_RGU_WF_SUBSYS_RST, v & ~MT_CBTOP_RGU_WF_SUBSYS_RST_WF_WHOLE_PATH);
  plat::sleep_ms(50);
  if (!wfsys_reset(error)) return false;
  log("hard reset complete (LPCTL=" + hex32(rr(MT_CONN_ON_LPCTL)) +
      " MISC=" + hex32(rr(MT_CONN_ON_MISC)) + ").");
  return true;
}

bool MtkDevice::open(const Options &options, std::string &error) {
  _verbose = options.verbose;
  if (options.country.size() == 2 && options.country != "ZZ" && options.country != "00") {
    _country = options.country;
  } else {
    _country = "US";
  }
  if (!probe(error, options.instance_id)) return false;
  if (is_mt7925()) {
    _mt7925_active_lab = options.mt7925_active_lab;
    if (options.country.size() != 2 || options.country == "ZZ" || options.country == "00") {
      _country = "00";
    }
    _channel = 0;
    _width_mhz = 20;
    if (!mt7925_load_firmware(options.firmware_dir, error)) {
      mt7925_close();
      return false;
    }
    return true;
  }
  /* Reset WF subsystem out of any previous OS driver firmware state into clean ROM boot. */
  if (!wfsys_reset(error)) return false;
  if (!driver_own(error)) return false;
  if (!dma_init(error)) return false;
  if (!load_firmware(options.firmware_dir, error)) return false;
  if (!mac_init(error)) return false;
  return true;
}

bool MtkDevice::set_address(const uint8_t address[6]) {
  if (is_mt7925()) return mt7925_set_address(address);
  if (std::memcmp(_mac.data(), address, 6) != 0) {
    _peers.fill(PeerEntry{});
    _pending_addba.fill(PendingAddba{});
    _pending_tx_addba.fill(PendingAddba{});
  }
  std::memcpy(_mac.data(), address, 6);

#pragma pack(push, 1)
  struct {
    uint8_t omac_idx;
    uint8_t band_idx;
    uint16_t pad;
    uint16_t tag;
    uint16_t len;
    uint8_t active;
    uint8_t link_idx;
    uint8_t omac_addr[6];
  } dev_req{};
#pragma pack(pop)
  dev_req.omac_idx = 0;
  dev_req.band_idx = 0;
  dev_req.tag = DEV_INFO_ACTIVE;
  dev_req.len = 12;
  dev_req.active = 1;
  dev_req.link_idx = 0;
  std::memcpy(dev_req.omac_addr, address, 6);

  if (!mcu_send_uni(MCU_UNI_CMD_DEV_INFO_UPDATE, &dev_req, sizeof(dev_req), true)) {
    log("WARNING: DEV_INFO_UPDATE failed");
    return false;
  }

  /* Register BSS 0 with AWDL BSSID 00:25:00:ff:94:73 so hardware ACKs unicast frames. */
#pragma pack(push, 1)
  struct {
    uint8_t bss_idx;
    uint8_t pad[3];
    uint16_t tag;
    uint16_t len;
    uint8_t active;
    uint8_t omac_idx;
    uint8_t hw_bss_idx;
    uint8_t band_idx;
    uint32_t conn_type;
    uint8_t conn_state;
    uint8_t wmm_idx;
    uint8_t bssid[6];
    uint16_t bmc_tx_wlan_idx;
    uint16_t bcn_interval;
    uint8_t dtim_period;
    uint8_t phymode;
    uint16_t sta_idx;
    uint16_t nonht_basic_phy;
    uint8_t phymode_ext;
    uint8_t link_idx;
  } bss_req{};
#pragma pack(pop)
  bss_req.bss_idx = 0;
  bss_req.tag = UNI_BSS_INFO_BASIC;
  bss_req.len = sizeof(bss_req) - 4;
  bss_req.active = 1;
  bss_req.omac_idx = 0;
  bss_req.hw_bss_idx = 0;
  bss_req.band_idx = 0;
  bss_req.conn_type = CONNECTION_IBSS_ADHOC;
  bss_req.conn_state = CONN_STATE_CONNECT;
  bss_req.wmm_idx = 0;
  static constexpr uint8_t kAwdlBssid[6] = {0x00, 0x25, 0x00, 0xff, 0x94, 0x73};
  std::memcpy(bss_req.bssid, kAwdlBssid, 6);
  bss_req.bmc_tx_wlan_idx = 0;
  bss_req.bcn_interval = 100;
  bss_req.dtim_period = 1;
  bss_req.phymode = 0xb1; /* 802.11a + HT5 + VHT + HE5 (Connac2 5 GHz HE80) */
  bss_req.sta_idx = 0;
  bss_req.nonht_basic_phy = 0x78; /* OFDM | HT | VHT | HE */

  if (!mcu_send_uni(MCU_UNI_CMD_BSS_INFO_UPDATE, &bss_req, sizeof(bss_req), true)) {
    log("WARNING: BSS_INFO_UPDATE failed");
    return false;
  }

  /* Register WTBL / STA record 0 (broadcast/mgmt global_wcid) so LMAC transmits frames. */
#pragma pack(push, 1)
  struct {
    uint8_t bss_idx;
    uint8_t wlan_idx_lo;
    uint16_t tlv_num;
    uint8_t is_tlv_append;
    uint8_t muar_idx;
    uint8_t wlan_idx_hi;
    uint8_t rsv;
    /* STA_REC_BASIC TLV (20 bytes) */
    uint16_t tag;
    uint16_t len;
    uint32_t conn_type;
    uint8_t conn_state;
    uint8_t qos;
    uint16_t aid;
    uint8_t peer_addr[6];
    uint16_t extra_info;
  } sta_req{};
#pragma pack(pop)
  sta_req.bss_idx = 0;
  sta_req.wlan_idx_lo = 0;
  sta_req.tlv_num = 1;
  sta_req.is_tlv_append = 1;
  sta_req.muar_idx = 0;
  sta_req.tag = STA_REC_BASIC;
  sta_req.len = 20;
  sta_req.conn_type = CONNECTION_INFRA_BC;
  sta_req.conn_state = CONN_STATE_PORT_SECURE;
  sta_req.qos = 1;
  std::memset(sta_req.peer_addr, 0xff, 6);
  sta_req.extra_info = EXTRA_INFO_VER | EXTRA_INFO_NEW;
  if (!mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, &sta_req, sizeof(sta_req), true)) {
    log("WARNING: STA_REC_UPDATE failed");
  }

  /* Configure EDCA WMM parameters for BSS 0 (matches mt7921_mcu_set_tx). */
#pragma pack(push, 1)
  struct EdcaAc {
    uint16_t cw_min;
    uint16_t cw_max;
    uint16_t txop;
    uint16_t aifs;
    uint8_t guardtime;
    uint8_t acm;
  };
  struct {
    EdcaAc edca[4];
    uint8_t bss_idx;
    uint8_t qos;
    uint8_t wmm_idx;
    uint8_t pad;
  } edca_req{};
#pragma pack(pop)
  for (int ac = 0; ac < 4; ac++) {
    edca_req.edca[ac].cw_min = 3;
    edca_req.edca[ac].cw_max = 7;
    edca_req.edca[ac].txop = 94; /* ~3 ms (94 * 32 us) for back-to-back A-MPDU bursts */
    edca_req.edca[ac].aifs = 2;
  }
  edca_req.bss_idx = 0;
  edca_req.qos = 1;
  edca_req.wmm_idx = 0;
  (void)mcu_send(MCU_CE_CMD_SET_EDCA_PARMS, 0, MCU_Q_SET, &edca_req, sizeof(edca_req), false);
  return true;
}

bool MtkDevice::add_omac(uint8_t omac, const uint8_t addr[6], const uint8_t bssid[6], bool enable) {
  if (is_mt7925()) return false;
#pragma pack(push, 1)
  struct {
    uint8_t omac_idx;
    uint8_t band_idx;
    uint16_t pad;
    uint16_t tag;
    uint16_t len;
    uint8_t active;
    uint8_t link_idx;
    uint8_t omac_addr[6];
  } dev_req{};
  struct {
    uint8_t bss_idx;
    uint8_t pad[3];
    uint16_t tag;
    uint16_t len;
    uint8_t active;
    uint8_t omac_idx;
    uint8_t hw_bss_idx;
    uint8_t band_idx;
    uint32_t conn_type;
    uint8_t conn_state;
    uint8_t wmm_idx;
    uint8_t bssid[6];
    uint16_t bmc_tx_wlan_idx;
    uint16_t bcn_interval;
    uint8_t dtim_period;
    uint8_t phymode;
    uint16_t sta_idx;
    uint16_t nonht_basic_phy;
    uint8_t phymode_ext;
    uint8_t link_idx;
  } bss_req{};
#pragma pack(pop)
  dev_req.omac_idx = omac;
  dev_req.band_idx = 0;
  dev_req.tag = DEV_INFO_ACTIVE;
  dev_req.len = 12;
  dev_req.active = enable ? 1u : 0u;
  dev_req.link_idx = 0;
  std::memcpy(dev_req.omac_addr, addr, 6);

  bss_req.bss_idx = omac;
  bss_req.tag = UNI_BSS_INFO_BASIC;
  bss_req.len = sizeof(bss_req) - 4;
  bss_req.active = enable ? 1u : 0u;
  bss_req.omac_idx = omac;
  bss_req.hw_bss_idx = omac;
  bss_req.band_idx = 0;
  bss_req.conn_type = CONNECTION_INFRA_AP; /* as mt76 for a monitor-like interface */
  bss_req.conn_state = CONN_STATE_CONNECT;
  bss_req.wmm_idx = 0;
  std::memcpy(bss_req.bssid, bssid, 6);
  bss_req.bmc_tx_wlan_idx = 0;
  bss_req.bcn_interval = 100;
  bss_req.dtim_period = 1;
  bss_req.phymode = 0x3f; /* A, B, G, GN, AN, AC */
  bss_req.sta_idx = 0;
  bss_req.nonht_basic_phy = 0x02; /* OFDM */

  bool ok = false;
  if (enable) {
    ok = mcu_send_uni(MCU_UNI_CMD_DEV_INFO_UPDATE, &dev_req, sizeof(dev_req), true) &&
         mcu_send_uni(MCU_UNI_CMD_BSS_INFO_UPDATE, &bss_req, sizeof(bss_req), true);
  } else {
    ok = mcu_send_uni(MCU_UNI_CMD_BSS_INFO_UPDATE, &bss_req, sizeof(bss_req), true) &&
         mcu_send_uni(MCU_UNI_CMD_DEV_INFO_UPDATE, &dev_req, sizeof(dev_req), true);
  }
  if (ok && enable) {
#pragma pack(push, 1)
    struct EdcaAc {
      uint16_t cw_min;
      uint16_t cw_max;
      uint16_t txop;
      uint16_t aifs;
      uint8_t guardtime;
      uint8_t acm;
    };
    struct {
      EdcaAc edca[4];
      uint8_t bss_idx;
      uint8_t qos;
      uint8_t wmm_idx;
      uint8_t pad;
    } edca_req{};
#pragma pack(pop)
    for (int ac = 0; ac < 4; ac++) {
      edca_req.edca[ac].cw_min = 3;
      edca_req.edca[ac].cw_max = 7;
      edca_req.edca[ac].txop = 94;
      edca_req.edca[ac].aifs = 2;
    }
    edca_req.bss_idx = omac;
    edca_req.qos = 1;
    edca_req.wmm_idx = 0;
    (void)mcu_send(MCU_CE_CMD_SET_EDCA_PARMS, 0, MCU_Q_SET, &edca_req, sizeof(edca_req), false);
  }
  return ok;
}

bool MtkDevice::set_station_identity(const uint8_t addr[6], const uint8_t bssid[6]) {
  if (is_mt7925()) return mt7925_set_station_identity(addr, bssid);
  if (_sta_iface_up) {
    (void)add_omac(kStationOmac, _sta_addr.data(), _sta_bssid.data(), false);
  }
  std::memcpy(_sta_addr.data(), addr, 6);
  std::memcpy(_sta_bssid.data(), bssid, 6);
  _sta_iface_up = add_omac(kStationOmac, _sta_addr.data(), _sta_bssid.data(), true);
  restore_rx_filter();
  return _sta_iface_up;
}

void MtkDevice::clear_station_identity() {
  if (is_mt7925()) { mt7925_clear_station_identity(); return; }
  if (!_sta_iface_up) return;
  (void)add_omac(kStationOmac, _sta_addr.data(), _sta_bssid.data(), false);
  _sta_iface_up = false;
  restore_rx_filter();
}

void MtkDevice::set_timing() { /* mt792x_mac_set_timeing, coverage class 0, short slot */
  const bool is_2ghz = _channel <= 14;
  const uint32_t cck = 231u | (48u << 16);
  const uint32_t ofdm = 60u | (28u << 16);
  const uint32_t sifs = is_2ghz ? 10u : 16u;
  const uint32_t slot = 9u;
  set(MT_ARB_SCR_BAND0, MT_ARB_SCR_TX_DISABLE | MT_ARB_SCR_RX_DISABLE);
  wr(MT_TMAC_CDTR_BAND0, cck);
  wr(MT_TMAC_ODTR_BAND0, ofdm);
  wr(MT_TMAC_ICR0_BAND0, 360u | (2u << 10) | (sifs << 16) | (slot << 24));
  rmw(MT_AGG_ACR0_BAND0, 0x3fffu, 0x49u);
  clear(MT_ARB_SCR_BAND0, MT_ARB_SCR_TX_DISABLE | MT_ARB_SCR_RX_DISABLE);
}

void MtkDevice::apply_rx_filter_mcu() {
  /* Configure firmware RX filter (matching Linux mt7921_configure_filter and
   * mt7921_mcu_set_beacon_filter(false)):
   * 1) mode=1 enables OTHER_BSS reception in firmware;
   * 2) mode=2 with MT7921_FIF_BIT_CLR clears DROP_OTHER_BEACON / DROP_OTHER_BSS /
   *    DROP_OTHER_UC / BSSID-drop bits in firmware's cached RFCR so channel switches
   *    during Wi-Fi scans do not re-enable DROP_OTHER_BEACON (#54, #66, #72).
   * Note: Linux mt7921_mcu_set_rxfilter passes wait_resp=false; firmware sends no ACK. */
#pragma pack(push, 1)
  struct {
    uint8_t rsv[4];
    uint8_t mode;
    uint8_t rsv2[3];
    uint32_t fif;
    uint32_t bit_map;
    uint8_t bit_op;
    uint8_t pad[51];
  } rxfilter_req{};
#pragma pack(pop)
  rxfilter_req.mode = 1;
  rxfilter_req.fif = MT7921_FILTER_ENABLE | MT7921_FILTER_OTHER_BSS;
  (void)mcu_send(MCU_CE_CMD_SET_RX_FILTER, 0, MCU_Q_SET, &rxfilter_req, sizeof(rxfilter_req),
                 false);

  rxfilter_req = {};
  rxfilter_req.mode = 2;
  rxfilter_req.fif = 0;
  rxfilter_req.bit_op = MT7921_FIF_BIT_CLR;
  rxfilter_req.bit_map = MT_WF_RFCR_DROP_OTHER_BEACON | MT_WF_RFCR_DROP_OTHER_BSS |
                         MT_WF_RFCR_DROP_OTHER_UC | MT_WF_RFCR_DROP_A2_BSSID |
                         MT_WF_RFCR_DROP_A3_BSSID | MT_WF_RFCR_DROP_A3_MAC |
                         MT_WF_RFCR_DROP_BCAST | MT_WF_RFCR_DROP_MCAST;
  (void)mcu_send(MCU_CE_CMD_SET_RX_FILTER, 0, MCU_Q_SET, &rxfilter_req, sizeof(rxfilter_req),
                 false);
}

void MtkDevice::restore_rx_filter() {
  if (is_mt7925()) return;
  const uint32_t rfcr = MT_WF_RFCR_DROP_FCSFAIL | MT_WF_RFCR_DROP_VERSION |
                        MT_WF_RFCR_DROP_CTS | MT_WF_RFCR_DROP_RTS |
                        MT_WF_RFCR_DROP_CTL_RSV | MT_WF_RFCR_DROP_NDPA |
                        MT_WF_RFCR_DROP_UNWANTED_CTL;
  wr(MT_WF_RFCR_BAND0, rfcr);
  /* Ensure an aborted/timed-out channel switch never leaves Band 0 RX disabled (#72). */
  clear(MT_ARB_SCR_BAND0, MT_ARB_SCR_TX_DISABLE | MT_ARB_SCR_RX_DISABLE);
}

bool MtkDevice::mcu_set_chan_cmd(uint8_t ext_cid, uint8_t ch, unsigned width_mhz,
                                 uint8_t switch_reason) {
#pragma pack(push, 1)
  struct {
    uint8_t control_ch;
    uint8_t center_ch;
    uint8_t bw;
    uint8_t tx_streams_num;
    uint8_t rx_streams;
    uint8_t switch_reason;
    uint8_t band_idx;
    uint8_t center_ch2;
    uint16_t cac_case;
    uint8_t channel_band;
    uint8_t rsv0;
    uint32_t outband_freq;
    uint8_t txpower_drop;
    uint8_t ap_bw;
    uint8_t ap_center_ch;
    uint8_t rsv1[57];
  } req{};
#pragma pack(pop)
  static_assert(sizeof(req) == 76, "chan_info req must be 76 bytes");

  req.control_ch = ch;
  req.center_ch = center_channel_for(ch, width_mhz);
  req.bw = (width_mhz == 80) ? CMD_CBW_80MHZ : (width_mhz == 40 ? CMD_CBW_40MHZ : CMD_CBW_20MHZ);
  req.tx_streams_num = 2; /* MT7922 is 2x2 */
  req.rx_streams = (ext_cid == MCU_EXT_CMD_CHANNEL_SWITCH) ? 2 : 0x3; /* num vs antenna mask */
  req.switch_reason = switch_reason;
  req.band_idx = 0;
  req.channel_band = (ch <= 14) ? 0 : 1; /* 0 = 2.4 GHz, 1 = 5 GHz */

  const unsigned timeout =
      (ext_cid == MCU_EXT_CMD_CHANNEL_SWITCH && _rx_path_set) ? move_timeout_ms : 3000u;
  return mcu_send(MCU_CMD_EXT_CID, ext_cid, MCU_Q_SET, &req, sizeof(req), true, nullptr, timeout);
}

bool MtkDevice::set_channel(uint8_t channel, unsigned width_mhz, uint8_t switch_reason) {
  if (is_mt7925()) return mt7925_set_channel(channel, width_mhz, switch_reason);
  if (channel <= 14) width_mhz = 20;
  const bool band_changed = !_rx_path_set || ((channel <= 14) != (_channel <= 14));
  if (band_changed) {
    if (!mcu_set_chan_cmd(MCU_EXT_CMD_SET_RX_PATH, channel, width_mhz, switch_reason)) return false;
  }
  if (!mcu_set_chan_cmd(MCU_EXT_CMD_CHANNEL_SWITCH, channel, width_mhz, switch_reason)) {
    apply_rx_filter_mcu();
    restore_rx_filter();
    return false;
  }

  if (!_rx_path_set) {
    apply_rx_filter_mcu();
    _rx_path_set = true;
  }
  /* Also clear DROP_OTHER_BEACON / DROP_OTHER_UC / DROP_OTHER_BSS directly in RFCR. */
  restore_rx_filter();

  _channel = channel;
  _width_mhz = width_mhz;
  set_timing();
  if (_verbose) {
    log("tuned to ch " + std::to_string(channel) + " (" + std::to_string(width_mhz) +
        " MHz) RFCR=" + hex32(rr(MT_WF_RFCR_BAND0)) +
        " DCR0=" + hex32(rr(MT_DMA_DCR0_BAND0)) +
        " ARB=" + hex32(rr(MT_ARB_SCR_BAND0)));
  }
  return true;
}

bool MtkDevice::start_monitor(uint8_t channel, unsigned width_mhz, const uint8_t address[6]) {
  if (is_mt7925()) return mt7925_start_monitor(channel, width_mhz, address);
  if (!set_address(address)) return false;
  return set_channel(channel, width_mhz);
}
} // namespace mtk
