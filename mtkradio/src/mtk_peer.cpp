// SPDX-License-Identifier: GPL-2.0-only
#include "mtk_dev.h"
#include "mtk_internal.h"
#include "mtk_platform.h"

#include <algorithm>
#include <cstring>

namespace mtk {
namespace {
std::string mac_str(const uint8_t mac[6]) {
  char buf[24];
  std::snprintf(buf, sizeof(buf), "%02x:%02x:%02x:%02x:%02x:%02x", mac[0], mac[1], mac[2], mac[3],
                mac[4], mac[5]);
  return buf;
}

/* Helper to build Connac2 MCU_UNI_CMD_STA_REC_UPDATE TLV payloads
 * (matching mtradio/src/mt7902_sta.cpp and mt76_connac_mcu.c). */
class StaReq {
public:
  StaReq(uint8_t wcid, uint8_t omac) {
    _b = {omac /* bss_idx */, wcid, 0, 0 /* tlv_num */, 1 /* is_tlv_append */,
          omac /* muar_idx */, 0 /* wlan_idx_hi */, 0};
  }
  uint8_t *add(uint16_t tag, uint16_t len) {
    const size_t at = put(tag, len);
    bump(2);
    return _b.data() + at;
  }
  void wtbl(uint8_t op, uint8_t wcid) {
    _wtbl = put(STA_REC_WTBL, 4);
    bump(2);
    _wtbl_hdr = _b.size();
    const uint8_t hdr[8] = {wcid, op, 0, 0, 0, 0, 0, 0};
    _b.insert(_b.end(), hdr, hdr + 8);
    grow_wtbl(8);
  }
  uint8_t *wadd(uint16_t tag, uint16_t len) {
    const size_t at = put(tag, len);
    bump(_wtbl_hdr + 2);
    grow_wtbl(len);
    return _b.data() + at;
  }
  const std::vector<uint8_t> &bytes() const { return _b; }

private:
  size_t put(uint16_t tag, uint16_t len) {
    const size_t at = _b.size();
    _b.resize(at + len, 0);
    std::memcpy(&_b[at], &tag, 2);
    std::memcpy(&_b[at + 2], &len, 2);
    return at;
  }
  void bump(size_t at) {
    uint16_t n = 0;
    std::memcpy(&n, &_b[at], 2);
    n++;
    std::memcpy(&_b[at], &n, 2);
  }
  void grow_wtbl(uint16_t by) {
    uint16_t len = 0;
    std::memcpy(&len, &_b[_wtbl + 2], 2);
    len = static_cast<uint16_t>(len + by);
    std::memcpy(&_b[_wtbl + 2], &len, 2);
  }
  std::vector<uint8_t> _b;
  size_t _wtbl = 0, _wtbl_hdr = 0;
};

template <class T> void put_le(uint8_t *at, size_t off, T v) {
  std::memcpy(at + off, &v, sizeof(v));
}
} // namespace

/* --------------------------------------------------------------------------
 * Hardware RX Block Ack & Peer WTBL Management (Connac2 MCU_UNI_CMD_STA_REC_UPDATE)
 * -------------------------------------------------------------------------- */
int MtkDevice::find_peer_wcid(const uint8_t mac[6]) {
  for (uint8_t wcid = 1; wcid < kApWcid; wcid++) {
    if (_peers[wcid].in_use && std::memcmp(_peers[wcid].mac.data(), mac, 6) == 0) {
      _peers[wcid].last_used_ms = plat::now_ms();
      return wcid;
    }
  }
  return -1;
}

bool MtkDevice::mcu_register_peer(uint8_t wcid, const uint8_t mac[6]) {
  if (is_mt7925()) return false;
  if (wcid == 0 || wcid >= kApWcid) return false;

  /* Clear WTBL admission counter before programming/reusing wcid. */
  rmw(MT_WTBL_UPDATE, MT_WTBL_UPDATE_WLAN_IDX,
      field_prep(MT_WTBL_UPDATE_WLAN_IDX, wcid) | MT_WTBL_UPDATE_ADM_COUNT_CLEAR);
  (void)poll_reg(MT_WTBL_UPDATE, MT_WTBL_UPDATE_BUSY, 0, 100);

#pragma pack(push, 1)
  struct PeerStaRecMsg {
    /* sta_req_hdr (8 B) */
    uint8_t bss_idx;
    uint8_t wlan_idx_lo;
    uint16_t tlv_num;
    uint8_t is_tlv_append;
    uint8_t muar_idx;
    uint8_t wlan_idx_hi;
    uint8_t rsv0;

    /* sta_rec_basic (20 B) */
    uint16_t basic_tag;
    uint16_t basic_len;
    uint32_t conn_type;
    uint8_t conn_state;
    uint8_t qos;
    uint16_t aid;
    uint8_t peer_addr[6];
    uint16_t extra_info;

    /* sta_rec_ht (8 B) */
    uint16_t ht_tag;
    uint16_t ht_len;
    uint16_t ht_cap;
    uint16_t ht_rsv;

    /* sta_rec_vht (16 B, Connac2) */
    uint16_t vht_tag;
    uint16_t vht_len;
    uint32_t vht_cap;
    uint16_t vht_rx_mcs_map;
    uint16_t vht_tx_mcs_map;
    uint8_t rts_bw_sig;
    uint8_t vht_rsv[3];

    /* STA_REC_WTBL outer TLV header (4 B) */
    uint16_t wtbl_tlv_tag;
    uint16_t wtbl_tlv_len;

    /* wtbl_req_hdr (8 B) */
    uint8_t wtbl_wlan_idx_lo;
    uint8_t wtbl_operation;
    uint16_t wtbl_tlv_num;
    uint8_t wtbl_wlan_idx_hi;
    uint8_t wtbl_rsv[3];

    /* wtbl_generic (20 B) */
    uint16_t gen_tag;
    uint16_t gen_len;
    uint8_t gen_peer_addr[6];
    uint8_t gen_muar_idx;
    uint8_t gen_skip_tx;
    uint8_t gen_cf_ack;
    uint8_t gen_qos;
    uint8_t gen_mesh;
    uint8_t gen_adm;
    uint16_t gen_partial_aid;
    uint8_t gen_baf_en;
    uint8_t gen_aad_om;

    /* wtbl_rx (12 B) */
    uint16_t rx_tag;
    uint16_t rx_len;
    uint8_t rx_rcid;
    uint8_t rx_rca1;
    uint8_t rx_rca2;
    uint8_t rx_rv;
    uint8_t rx_rsv[4];

    /* wtbl_hdr_trans (8 B) */
    uint16_t htr_tag;
    uint16_t htr_len;
    uint8_t htr_to_ds;
    uint8_t htr_from_ds;
    uint8_t htr_no_rx_trans;
    uint8_t htr_rsv;

    /* wtbl_ht (12 B) */
    uint16_t wht_tag;
    uint16_t wht_len;
    uint8_t wht_ht;
    uint8_t wht_ldpc;
    uint8_t wht_af;
    uint8_t wht_mm;
    uint8_t wht_rsv[4];

    /* wtbl_vht (12 B) */
    uint16_t wvht_tag;
    uint16_t wvht_len;
    uint8_t wvht_ldpc;
    uint8_t wvht_dyn_bw;
    uint8_t wvht_vht;
    uint8_t wvht_txop_ps;
    uint8_t wvht_rsv[4];
  };
#pragma pack(pop)
  static_assert(sizeof(PeerStaRecMsg) == 128, "PeerStaRecMsg must be 128 bytes");

  PeerStaRecMsg req{};
  req.bss_idx = 0;
  req.wlan_idx_lo = wcid;
  req.tlv_num = 4;
  req.is_tlv_append = 1;
  req.muar_idx = 0;

  req.basic_tag = STA_REC_BASIC;
  req.basic_len = 20;
  req.conn_type = CONNECTION_IBSS_ADHOC;
  req.conn_state = CONN_STATE_PORT_SECURE;
  req.qos = 1;
  req.aid = wcid;
  std::memcpy(req.peer_addr, mac, 6);
  req.extra_info = EXTRA_INFO_VER | EXTRA_INFO_NEW;

  req.ht_tag = STA_REC_HT;
  req.ht_len = 8;
  req.ht_cap = 0x016fu; /* HT RX LDPC, 40 MHz, SMPS disabled, SGI20/40, RX STBC 1, Max AMSDU 3839B */

  req.vht_tag = STA_REC_VHT;
  req.vht_len = 16;
  req.vht_cap = 0x03800130u; /* Max MPDU 3895B, RX LDPC, SGI80, RX STBC 1, Max AMPDU Exp 7 (1 MiB) */
  req.vht_rx_mcs_map = 0xfffau; /* 2SS MCS 0-9 */
  req.vht_tx_mcs_map = 0xfffau; /* 2SS MCS 0-9 */

  req.wtbl_tlv_tag = STA_REC_WTBL;
  req.wtbl_tlv_len = 76; /* 4 + 8 + 20 + 12 + 8 + 12 + 12 */

  req.wtbl_wlan_idx_lo = wcid;
  req.wtbl_operation = WTBL_RESET_AND_SET;
  req.wtbl_tlv_num = 5;

  req.gen_tag = WTBL_GENERIC;
  req.gen_len = 20;
  std::memcpy(req.gen_peer_addr, mac, 6);
  req.gen_qos = 1;
  req.gen_partial_aid = wcid;

  req.rx_tag = WTBL_RX;
  req.rx_len = 12;
  req.rx_rca1 = 1;
  req.rx_rca2 = 1;
  req.rx_rv = 1;

  req.htr_tag = WTBL_HDR_TRANS;
  req.htr_len = 8;
  req.htr_no_rx_trans = 1;

  req.wht_tag = WTBL_HT;
  req.wht_len = 12;
  req.wht_ht = 1;
  req.wht_ldpc = 1;
  req.wht_af = 7; /* max(ht_af=3, vht_af=7) for 1 MiB VHT A-MPDU */

  req.wvht_tag = WTBL_VHT;
  req.wvht_len = 12;
  req.wvht_ldpc = 1;
  req.wvht_vht = 1;

  if (!mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, &req, sizeof(req), true)) {
    log("WARNING: peer STA_REC_UPDATE failed for wcid=" + std::to_string(wcid) + " peer=" +
        mac_str(mac));
    return false;
  }

  /* Follow-up STA_REC_UPDATE: program Connac2 PHY + HE + HE_V2 + RA + STATE
   * (80 MHz 2SS MCS 0-11, LDPC, A-MSDU in A-MPDU) so firmware RA can ramp to HE80 2SS. */
  {
    constexpr size_t kPhyBytes = 12, kHeBytes = 28, kHeV2Bytes = 28, kRaBytes = 16, kStateBytes = 12;
    uint8_t ext[8 + kPhyBytes + kHeBytes + kHeV2Bytes + kRaBytes + kStateBytes]{};
    ext[0] = 0; /* bss_idx */
    ext[1] = wcid;
    ext[2] = 5; /* tlv_num */
    ext[4] = 1; /* is_tlv_append */
    ext[5] = 0; /* muar_idx */

    auto put16 = [](uint8_t *p, uint16_t v) {
      p[0] = static_cast<uint8_t>(v & 0xffu);
      p[1] = static_cast<uint8_t>(v >> 8);
    };
    auto put32 = [](uint8_t *p, uint32_t v) {
      p[0] = static_cast<uint8_t>(v & 0xffu);
      p[1] = static_cast<uint8_t>((v >> 8) & 0xffu);
      p[2] = static_cast<uint8_t>((v >> 16) & 0xffu);
      p[3] = static_cast<uint8_t>((v >> 24) & 0xffu);
    };

    uint8_t *phy = ext + 8;
    put16(phy, 0x15); /* STA_REC_PHY */
    put16(phy + 2, kPhyBytes);
    put16(phy + 4, 0x0540);
    phy[6] = (1u << 3) | (1u << 4) | (1u << 5) | (1u << 6); /* OFDM | HT | VHT | HE */
    phy[7] = 0x1du; /* HT AMPDU: 16 KiB, 16 us fallback */

    uint8_t *he = phy + kPhyBytes;
    put16(he, 0x0e); /* STA_REC_HE */
    put16(he + 2, kHeBytes);
    put32(he + 4, (1u << 6) | (1u << 4)); /* LDPC | A-MSDU in A-MPDU */
    he[10] = 2; /* 80 MHz directly */
    he[18] = 2; /* 16 us nominal packet padding */
    put16(he + 20, 0xfffau); /* 2SS MCS 0-11 */

    uint8_t *he_v2 = he + kHeBytes;
    put16(he_v2, 0x19); /* STA_REC_HE_V2 */
    put16(he_v2 + 2, kHeV2Bytes);
    he_v2[8] = 0x40; /* A-MSDU in A-MPDU */
    he_v2[10] = 0x04; /* 5 GHz 40/80 MHz */
    he_v2[11] = 0x20; /* LDPC */
    he_v2[21] = 2;
    put16(he_v2 + 22, 0xfffau); /* 2SS MCS 0-11 */

    uint8_t *ra = he_v2 + kHeV2Bytes;
    put16(ra, 0x01); /* STA_REC_RA */
    put16(ra + 2, kRaBytes);
    put16(ra + 4, 0x3fc0); /* 5 GHz OFDM legacy rates */
    ra[6] = 0xff; /* HT MCS 0-7 */
    ra[7] = 0xff; /* HT MCS 8-15 (2SS) */

    uint8_t *st = ra + kRaBytes;
    put16(st, 0x07); /* STA_REC_STATE */
    put16(st + 2, kStateBytes);
    st[8] = 2; /* Associated */
    st[9] = 2 | (1u << 4); /* 80 MHz | 2SS */

    if (!mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, ext, sizeof(ext), true)) {
      log("WARNING: peer HE/RA STA_REC_UPDATE failed for wcid=" + std::to_string(wcid));
    }
  }
  return true;
}

int MtkDevice::get_or_add_peer_wcid(const uint8_t mac[6]) {
  const int existing = find_peer_wcid(mac);
  if (existing > 0) return existing;

  uint8_t chosen = 0;
  uint64_t oldest_ts = ~0ULL;
  for (uint8_t wcid = 1; wcid < kApWcid; wcid++) {
    if (!_peers[wcid].in_use) {
      chosen = wcid;
      break;
    }
    if (_peers[wcid].last_used_ms < oldest_ts) {
      oldest_ts = _peers[wcid].last_used_ms;
      chosen = wcid;
    }
  }
  if (chosen == 0 || chosen >= kApWcid) return -1;

  if (!mcu_register_peer(chosen, mac)) return -1;

  _peers[chosen].in_use = true;
  std::memcpy(_peers[chosen].mac.data(), mac, 6);
  _peers[chosen].tx_ba_active.fill(false);
  _peers[chosen].last_used_ms = plat::now_ms();
  log("registered AWDL peer wcid=" + std::to_string(chosen) + " mac=" + mac_str(mac));
  return chosen;
}

bool MtkDevice::mcu_set_rx_ba(uint8_t wcid, const uint8_t mac[6], uint8_t tid, uint16_t ssn,
                              uint16_t winsize, bool amsdu, bool enable) {
  if (wcid == 0 || wcid >= MT792X_WTBL_RESERVED || tid >= 8) return false;

#pragma pack(push, 1)
  struct WtblBaMsg {
    /* sta_req_hdr (8 B) */
    uint8_t bss_idx;
    uint8_t wlan_idx_lo;
    uint16_t tlv_num;
    uint8_t is_tlv_append;
    uint8_t muar_idx;
    uint8_t wlan_idx_hi;
    uint8_t rsv0;

    /* STA_REC_WTBL outer TLV header (4 B) */
    uint16_t wtbl_tlv_tag;
    uint16_t wtbl_tlv_len;

    /* wtbl_req_hdr (8 B) */
    uint8_t wtbl_wlan_idx_lo;
    uint8_t wtbl_operation;
    uint16_t wtbl_tlv_num;
    uint8_t wtbl_wlan_idx_hi;
    uint8_t wtbl_rsv[3];

    /* wtbl_ba (28 B) */
    uint16_t ba_tag;
    uint16_t ba_len;
    uint8_t ba_tid;
    uint8_t ba_type;
    uint8_t ba_rsv0[2];
    uint16_t ba_sn;
    uint8_t ba_en;
    uint8_t ba_winsize_idx;
    uint16_t ba_winsize;
    uint8_t peer_addr[6];
    uint8_t rst_ba_tid;
    uint8_t rst_ba_sel;
    uint8_t rst_ba_sb;
    uint8_t band_idx;
    uint8_t ba_rsv1[4];
  };

  struct StaRecBaMsg {
    /* sta_req_hdr (8 B) */
    uint8_t bss_idx;
    uint8_t wlan_idx_lo;
    uint16_t tlv_num;
    uint8_t is_tlv_append;
    uint8_t muar_idx;
    uint8_t wlan_idx_hi;
    uint8_t rsv0;

    /* sta_rec_ba (12 B) */
    uint16_t ba_tag;
    uint16_t ba_len;
    uint8_t ba_tid;
    uint8_t ba_type;
    uint8_t ba_amsdu;
    uint8_t ba_en;
    uint16_t ba_ssn;
    uint16_t ba_winsize;
  };
#pragma pack(pop)
  static_assert(sizeof(WtblBaMsg) == 48, "WtblBaMsg must be 48 bytes");
  static_assert(sizeof(StaRecBaMsg) == 20, "StaRecBaMsg must be 20 bytes");

  /* Msg 1: STA_REC_WTBL + WTBL_BA (48 B) */
  WtblBaMsg msg1{};
  msg1.bss_idx = 0;
  msg1.wlan_idx_lo = wcid;
  msg1.tlv_num = 1;
  msg1.is_tlv_append = 1;
  msg1.wtbl_tlv_tag = STA_REC_WTBL;
  msg1.wtbl_tlv_len = 40; /* 4 + 8 + 28 */
  msg1.wtbl_wlan_idx_lo = wcid;
  msg1.wtbl_operation = WTBL_SET;
  msg1.wtbl_tlv_num = 1;
  msg1.ba_tag = WTBL_BA;
  msg1.ba_len = 28;
  msg1.ba_tid = tid;
  msg1.ba_type = MT_BA_TYPE_RECIPIENT;
  msg1.ba_winsize = enable ? winsize : 0u;
  std::memcpy(msg1.peer_addr, mac, 6);
  msg1.rst_ba_tid = tid;
  msg1.rst_ba_sel = RST_BA_MAC_TID_MATCH;
  msg1.rst_ba_sb = 1;
  msg1.band_idx = 0;

  if (!mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, &msg1, sizeof(msg1), true)) {
    log("WARNING: WTBL_BA update failed for wcid=" + std::to_string(wcid) + " tid=" +
        std::to_string(tid));
    return false;
  }

  /* Msg 2: STA_REC_BA (20 B) */
  StaRecBaMsg msg2{};
  msg2.bss_idx = 0;
  msg2.wlan_idx_lo = wcid;
  msg2.tlv_num = 1;
  msg2.is_tlv_append = 1;
  msg2.ba_tag = STA_REC_BA;
  msg2.ba_len = 12;
  msg2.ba_tid = tid;
  msg2.ba_type = MT_BA_TYPE_RECIPIENT;
  msg2.ba_amsdu = amsdu ? 1u : 0u;
  msg2.ba_en = enable ? static_cast<uint8_t>(1u << tid) : 0u;
  msg2.ba_ssn = ssn;
  msg2.ba_winsize = winsize;

  if (!mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, &msg2, sizeof(msg2), true)) {
    log("WARNING: STA_REC_BA update failed for wcid=" + std::to_string(wcid) + " tid=" +
        std::to_string(tid));
    return false;
  }

  log(std::string(enable ? "HW RX BA enabled" : "HW RX BA disabled") + " wcid=" +
      std::to_string(wcid) + " peer=" + mac_str(mac) + " tid=" + std::to_string(tid) +
      " ssn=" + std::to_string(ssn) + " win=" + std::to_string(winsize) +
      " amsdu=" + std::to_string(amsdu ? 1 : 0));
  return true;
}

bool MtkDevice::mcu_set_tx_ba(uint8_t wcid, const uint8_t mac[6], uint8_t tid, uint16_t ssn,
                              uint16_t winsize, bool amsdu, bool enable) {
  if (wcid == 0 || wcid >= MT792X_WTBL_RESERVED || tid >= 8) return false;

#pragma pack(push, 1)
  struct WtblBaMsg {
    /* sta_req_hdr (8 B) */
    uint8_t bss_idx;
    uint8_t wlan_idx_lo;
    uint16_t tlv_num;
    uint8_t is_tlv_append;
    uint8_t muar_idx;
    uint8_t wlan_idx_hi;
    uint8_t rsv0;

    /* STA_REC_WTBL outer TLV header (4 B) */
    uint16_t wtbl_tlv_tag;
    uint16_t wtbl_tlv_len;

    /* wtbl_req_hdr (8 B) */
    uint8_t wtbl_wlan_idx_lo;
    uint8_t wtbl_operation;
    uint16_t wtbl_tlv_num;
    uint8_t wtbl_wlan_idx_hi;
    uint8_t wtbl_rsv[3];

    /* wtbl_ba (28 B) */
    uint16_t ba_tag;
    uint16_t ba_len;
    uint8_t ba_tid;
    uint8_t ba_type;
    uint8_t ba_rsv0[2];
    uint16_t ba_sn;
    uint8_t ba_en;
    uint8_t ba_winsize_idx;
    uint16_t ba_winsize;
    uint8_t peer_addr[6];
    uint8_t rst_ba_tid;
    uint8_t rst_ba_sel;
    uint8_t rst_ba_sb;
    uint8_t band_idx;
    uint8_t ba_rsv1[4];
  };

  struct StaRecBaMsg {
    /* sta_req_hdr (8 B) */
    uint8_t bss_idx;
    uint8_t wlan_idx_lo;
    uint16_t tlv_num;
    uint8_t is_tlv_append;
    uint8_t muar_idx;
    uint8_t wlan_idx_hi;
    uint8_t rsv0;

    /* sta_rec_ba (12 B) */
    uint16_t ba_tag;
    uint16_t ba_len;
    uint8_t ba_tid;
    uint8_t ba_type;
    uint8_t ba_amsdu;
    uint8_t ba_en;
    uint16_t ba_ssn;
    uint16_t ba_winsize;
  };
#pragma pack(pop)
  static_assert(sizeof(WtblBaMsg) == 48, "WtblBaMsg must be 48 bytes");
  static_assert(sizeof(StaRecBaMsg) == 20, "StaRecBaMsg must be 20 bytes");

  static constexpr uint8_t kBaRange[8] = {4, 8, 12, 24, 36, 48, 54, 64};
  uint8_t winsize_idx = 0;
  if (enable) {
    for (int i = 7; i > 0; i--) {
      if (winsize >= kBaRange[i]) {
        winsize_idx = static_cast<uint8_t>(i);
        break;
      }
    }
  }

  /* Msg 1: STA_REC_WTBL + WTBL_BA (Originator, 48 B) */
  WtblBaMsg msg1{};
  msg1.bss_idx = 0;
  msg1.wlan_idx_lo = wcid;
  msg1.tlv_num = 1;
  msg1.is_tlv_append = 1;
  msg1.wtbl_tlv_tag = STA_REC_WTBL;
  msg1.wtbl_tlv_len = 40; /* 4 + 8 + 28 */
  msg1.wtbl_wlan_idx_lo = wcid;
  msg1.wtbl_operation = WTBL_SET;
  msg1.wtbl_tlv_num = 1;
  msg1.ba_tag = WTBL_BA;
  msg1.ba_len = 28;
  msg1.ba_tid = tid;
  msg1.ba_type = MT_BA_TYPE_ORIGINATOR;
  msg1.ba_sn = ssn;
  msg1.ba_en = enable ? 1u : 0u;
  msg1.ba_winsize_idx = winsize_idx;
  msg1.ba_winsize = enable ? winsize : 0u;

  if (!mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, &msg1, sizeof(msg1), true)) {
    log("WARNING: TX WTBL_BA update failed for wcid=" + std::to_string(wcid) + " tid=" +
        std::to_string(tid));
    return false;
  }

  /* Msg 2: STA_REC_BA (Originator, 20 B) */
  StaRecBaMsg msg2{};
  msg2.bss_idx = 0;
  msg2.wlan_idx_lo = wcid;
  msg2.tlv_num = 1;
  msg2.is_tlv_append = 1;
  msg2.ba_tag = STA_REC_BA;
  msg2.ba_len = 12;
  msg2.ba_tid = tid;
  msg2.ba_type = MT_BA_TYPE_ORIGINATOR;
  msg2.ba_amsdu = amsdu ? 1u : 0u;
  msg2.ba_en = enable ? static_cast<uint8_t>(1u << tid) : 0u;
  msg2.ba_ssn = ssn;
  msg2.ba_winsize = winsize;

  if (!mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, &msg2, sizeof(msg2), true)) {
    log("WARNING: TX STA_REC_BA update failed for wcid=" + std::to_string(wcid) + " tid=" +
        std::to_string(tid));
    return false;
  }

  _peers[wcid].tx_ba_active[tid] = enable;
  log(std::string(enable ? "HW TX BA enabled" : "HW TX BA disabled") + " wcid=" +
      std::to_string(wcid) + " peer=" + mac_str(mac) + " tid=" + std::to_string(tid) +
      " ssn=" + std::to_string(ssn) + " win=" + std::to_string(winsize) +
      " amsdu=" + std::to_string(amsdu ? 1 : 0));
  return true;
}

void MtkDevice::snoop_rx_ba(const uint8_t *frame, size_t len) {
  if (len < 24 || (frame[0] & 0xfcu) != 0xd0u) return; /* Management Action only */
  if (std::memcmp(frame + 4, _mac.data(), 6) != 0) return; /* DA must be us */

  const uint16_t fc = read_le16(frame);
  const size_t hdr_len = ieee80211_hdrlen(fc);
  if (len < hdr_len + 6) return;

  const uint8_t *body = frame + hdr_len;
  if (body[0] != 3u) return; /* Category 3 = Block Ack */
  const uint8_t *peer_mac = frame + 10; /* SA */

  if (body[1] == 0u && len >= hdr_len + 9) { /* Incoming ADDBA Request -> RX BA */
    const uint8_t token = body[2];
    const uint16_t params = read_le16(body + 3);
    const bool amsdu = (params & 1u) != 0;
    const uint8_t tid = static_cast<uint8_t>((params >> 2) & 0x0fu);
    const uint16_t ssn = static_cast<uint16_t>((read_le16(body + 7) >> 4) & 0x0fffu);

    size_t slot = 0;
    uint64_t oldest_ts = ~0ULL;
    for (size_t i = 0; i < _pending_addba.size(); i++) {
      const auto &e = _pending_addba[i];
      if (e.valid && e.tid == tid && e.token == token &&
          std::memcmp(e.peer_mac.data(), peer_mac, 6) == 0) {
        slot = i;
        break;
      }
      if (!e.valid) {
        slot = i;
        oldest_ts = 0;
        break;
      }
      if (e.ts_ms < oldest_ts) {
        oldest_ts = e.ts_ms;
        slot = i;
      }
    }
    auto &dst = _pending_addba[slot];
    dst.valid = true;
    std::memcpy(dst.peer_mac.data(), peer_mac, 6);
    dst.tid = tid;
    dst.token = token;
    dst.ssn = ssn;
    dst.amsdu = amsdu;
    dst.ts_ms = plat::now_ms();
  } else if (body[1] == 1u && len >= hdr_len + 9) { /* Incoming ADDBA Response -> TX BA */
    const uint16_t status = read_le16(body + 3);
    if (status != 0u) return;

    const uint8_t token = body[2];
    const uint16_t params = read_le16(body + 5);
    const uint8_t tid = static_cast<uint8_t>((params >> 2) & 0x0fu);
    const uint16_t raw_win = static_cast<uint16_t>((params >> 6) & 0x03ffu);
    const uint16_t winsize = std::clamp<uint16_t>(raw_win, 1u, 64u);

    uint16_t ssn = 0;
    bool amsdu = (params & 1u) != 0;
    for (auto &e : _pending_tx_addba) {
      if (e.valid && e.tid == tid && e.token == token &&
          std::memcmp(e.peer_mac.data(), peer_mac, 6) == 0) {
        ssn = e.ssn;
        amsdu = amsdu && e.amsdu;
        e.valid = false;
        break;
      }
    }

    const int wcid = get_or_add_peer_wcid(peer_mac);
    if (wcid > 0) {
      (void)mcu_set_tx_ba(static_cast<uint8_t>(wcid), peer_mac, tid, ssn, winsize, amsdu, true);
    }
  } else if (body[1] == 2u && len >= hdr_len + 6) { /* DELBA */
    const uint16_t params = read_le16(body + 2);
    const uint8_t initiator = static_cast<uint8_t>((params >> 11) & 1u);
    const uint8_t tid = static_cast<uint8_t>((params >> 12) & 0x0fu);
    const int wcid = find_peer_wcid(peer_mac);
    if (wcid > 0) {
      if (initiator == 1u) {
        (void)mcu_set_rx_ba(static_cast<uint8_t>(wcid), peer_mac, tid, 0, 0, false, false);
      } else {
        (void)mcu_set_tx_ba(static_cast<uint8_t>(wcid), peer_mac, tid, 0, 0, false, false);
      }
    }
  }
}

void MtkDevice::snoop_tx_ba(const uint8_t *frame, size_t len) {
  if (len < 24 || (frame[0] & 0xfcu) != 0xd0u) return; /* Management Action only */
  const uint16_t fc = read_le16(frame);
  const size_t hdr_len = ieee80211_hdrlen(fc);
  if (len < hdr_len + 6) return;

  const uint8_t *body = frame + hdr_len;
  if (body[0] != 3u) return; /* Category 3 = Block Ack */
  const uint8_t *peer_mac = frame + 4; /* DA */

  if (body[1] == 0u && len >= hdr_len + 9) { /* Outgoing ADDBA Request -> track for TX BA */
    const uint8_t token = body[2];
    const uint16_t params = read_le16(body + 3);
    const bool amsdu = (params & 1u) != 0;
    const uint8_t tid = static_cast<uint8_t>((params >> 2) & 0x0fu);
    const uint16_t ssn = static_cast<uint16_t>((read_le16(body + 7) >> 4) & 0x0fffu);

    size_t slot = 0;
    uint64_t oldest_ts = ~0ULL;
    for (size_t i = 0; i < _pending_tx_addba.size(); i++) {
      const auto &e = _pending_tx_addba[i];
      if (e.valid && e.tid == tid && e.token == token &&
          std::memcmp(e.peer_mac.data(), peer_mac, 6) == 0) {
        slot = i;
        break;
      }
      if (!e.valid) {
        slot = i;
        oldest_ts = 0;
        break;
      }
      if (e.ts_ms < oldest_ts) {
        oldest_ts = e.ts_ms;
        slot = i;
      }
    }
    auto &dst = _pending_tx_addba[slot];
    dst.valid = true;
    std::memcpy(dst.peer_mac.data(), peer_mac, 6);
    dst.tid = tid;
    dst.token = token;
    dst.ssn = ssn;
    dst.amsdu = amsdu;
    dst.ts_ms = plat::now_ms();
  } else if (body[1] == 1u && len >= hdr_len + 9) { /* Outgoing ADDBA Response -> RX BA */
    const uint16_t status = read_le16(body + 3);
    if (status != 0u) return;

    const uint8_t token = body[2];
    const uint16_t params = read_le16(body + 5);
    const uint8_t tid = static_cast<uint8_t>((params >> 2) & 0x0fu);
    const uint16_t raw_win = static_cast<uint16_t>((params >> 6) & 0x03ffu);
    const uint16_t winsize = std::clamp<uint16_t>(raw_win, 1u, 64u);

    uint16_t ssn = 0;
    bool amsdu = (params & 1u) != 0;
    for (auto &e : _pending_addba) {
      if (e.valid && e.tid == tid && e.token == token &&
          std::memcmp(e.peer_mac.data(), peer_mac, 6) == 0) {
        ssn = e.ssn;
        amsdu = amsdu && e.amsdu;
        e.valid = false;
        break;
      }
    }

    const int wcid = get_or_add_peer_wcid(peer_mac);
    if (wcid > 0) {
      (void)mcu_set_rx_ba(static_cast<uint8_t>(wcid), peer_mac, tid, ssn, winsize, amsdu, true);
    }
  } else if (body[1] == 2u && len >= hdr_len + 6) { /* Outgoing DELBA */
    const uint16_t params = read_le16(body + 2);
    const uint8_t initiator = static_cast<uint8_t>((params >> 11) & 1u);
    const uint8_t tid = static_cast<uint8_t>((params >> 12) & 0x0fu);
    const int wcid = find_peer_wcid(peer_mac);
    if (wcid > 0) {
      if (initiator == 0u) {
        (void)mcu_set_rx_ba(static_cast<uint8_t>(wcid), peer_mac, tid, 0, 0, false, false);
      } else {
        (void)mcu_set_tx_ba(static_cast<uint8_t>(wcid), peer_mac, tid, 0, 0, false, false);
      }
    }
  }
}

bool MtkDevice::sta_add(uint8_t wcid, const uint8_t peer[6], const PeerCaps &caps, uint8_t omac) {
  if (is_mt7925()) return mt7925_sta_add(wcid, peer, caps, omac);
  if (wcid == 0 || wcid >= MT792X_WTBL_RESERVED) return false;

  rmw(MT_WTBL_UPDATE, MT_WTBL_UPDATE_WLAN_IDX,
      field_prep(MT_WTBL_UPDATE_WLAN_IDX, wcid) | MT_WTBL_UPDATE_ADM_COUNT_CLEAR);
  (void)poll_reg(MT_WTBL_UPDATE, MT_WTBL_UPDATE_BUSY, 0, 100);

  StaReq r(wcid, omac);
  { /* mt76_connac_mcu_sta_basic_tlv */
    uint8_t *t = r.add(STA_REC_BASIC, 20);
    put_le<uint32_t>(t, 4, CONNECTION_INFRA_STA);
    t[8] = CONN_STATE_PORT_SECURE;
    t[9] = 1; /* qos */
    std::memcpy(t + 12, peer, 6);
    put_le<uint16_t>(t, 18, EXTRA_INFO_VER | EXTRA_INFO_NEW);
  }
  { /* mt76_connac_mcu_sta_tlv */
    uint8_t *ht = r.add(STA_REC_HT, 8);
    put_le<uint16_t>(ht, 4, caps.ht_cap);
    if (caps.vht) {
      uint8_t *vht = r.add(STA_REC_VHT, 16);
      put_le<uint32_t>(vht, 4, caps.vht_cap);
      put_le<uint16_t>(vht, 8, caps.vht_mcs);
      put_le<uint16_t>(vht, 10, caps.vht_mcs);
    }
    uint8_t *phy = r.add(STA_REC_PHY, 12);
    put_le<uint16_t>(phy, 4, _channel > 14 ? 0x15u : 0x0fu);
    phy[6] = static_cast<uint8_t>(_channel > 14 ? (bit(3) | bit(4) | (caps.vht ? bit(5) : 0u))
                                                : (bit(0) | bit(1) | bit(4)));
    phy[7] = static_cast<uint8_t>((caps.ampdu_params & 0x3u) | (caps.ampdu_params & 0x1cu));
    uint8_t *ra = r.add(STA_REC_RA, 16);
    put_le<uint16_t>(ra, 4, static_cast<uint16_t>(_channel > 14 ? (0xffu << 6) : ((0xffu << 6) | 0xfu)));
    ra[6] = caps.rx_mcs[0];
    ra[7] = caps.rx_mcs[1];
    uint8_t *st = r.add(STA_REC_STATE, 12);
    st[8] = STA_STATE_ASSOC;
    if (caps.vht || omac) {
      st[9] = static_cast<uint8_t>(caps.bw | ((caps.nss > 0 ? caps.nss - 1 : 0) << 4));
    }
  }
  r.wtbl(WTBL_RESET_AND_SET, wcid);
  { /* mt76_connac_mcu_wtbl_generic_tlv, _hdr_trans_tlv, _ht_tlv */
    uint8_t *g = r.wadd(WTBL_GENERIC, 20);
    std::memcpy(g + 4, peer, 6);
    g[10] = omac; /* muar_idx */
    g[13] = 1;    /* qos */
    uint8_t *rx = r.wadd(WTBL_RX, 12);
    rx[5] = 0; /* rca1: 0 under CONNECTION_INFRA_AP */
    rx[6] = 1; /* rca2 */
    rx[7] = 1; /* rv */
    uint8_t *h = r.wadd(WTBL_HDR_TRANS, 8);
    h[5] = 1; /* from_ds */
    h[6] = 1; /* no_rx_trans: raw 802.11 */
    uint8_t af = caps.ampdu_params & 0x3u;
    uint8_t *ht = r.wadd(WTBL_HT, 12);
    ht[4] = 1;
    ht[5] = (caps.ht_cap & 0x1u) ? 1u : 0u; /* LDPC */
    ht[7] = static_cast<uint8_t>((caps.ampdu_params >> 2) & 0x7u);
    if (caps.vht) {
      uint8_t *vht = r.wadd(WTBL_VHT, 12);
      vht[4] = (caps.vht_cap & bit(4)) ? 1u : 0u; /* RXLDPC */
      vht[6] = 1;
      af = std::max<uint8_t>(af, static_cast<uint8_t>((caps.vht_cap >> 23) & 0x7u));
    }
    ht[6] = af;
    (void)r.wadd(WTBL_SMPS, 8);
  }
  const auto &b = r.bytes();
  const bool ok = mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, b.data(), b.size(), true, sta_cmd_timeout_ms);
  log(std::string("station ") + std::to_string(wcid) + " (" + mac_str(peer) + ") " +
      (ok ? "added" : "not added"));
  return ok;
}

bool MtkDevice::sta_remove(uint8_t wcid, const uint8_t peer[6], uint8_t omac) {
  if (is_mt7925()) return mt7925_sta_remove(wcid, peer, omac);
  if (wcid == 0 || wcid >= MT792X_WTBL_RESERVED) return false;
  StaReq r(wcid, omac);
  uint8_t *t = r.add(STA_REC_BASIC, 20);
  put_le<uint32_t>(t, 4, CONNECTION_INFRA_STA);
  t[8] = CONN_STATE_DISCONNECT;
  std::memcpy(t + 12, peer, 6);
  put_le<uint16_t>(t, 18, EXTRA_INFO_VER);
  r.wtbl(WTBL_RESET_AND_SET, wcid);
  const auto &b = r.bytes();
  return mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, b.data(), b.size(), true, sta_cmd_timeout_ms);
}

bool MtkDevice::sta_ba(uint8_t wcid, const uint8_t peer[6], uint8_t tid, uint16_t ssn, uint16_t win,
                       bool tx, bool enable, uint8_t omac) {
  if (is_mt7925()) return mt7925_sta_ba(wcid, peer, tid, ssn, win, tx, enable, omac);
  if (wcid == 0 || wcid >= MT792X_WTBL_RESERVED || tid >= 8) return false;
  { /* mt76_connac_mcu_wtbl_ba_tlv */
    StaReq r(wcid, omac);
    r.wtbl(WTBL_SET, wcid);
    uint8_t *ba = r.wadd(WTBL_BA, 28);
    ba[4] = tid;
    if (tx) {
      ba[5] = MT_BA_TYPE_ORIGINATOR;
      put_le<uint16_t>(ba, 8, enable ? ssn : 0u);
      ba[10] = enable ? 1u : 0u;
    } else {
      ba[5] = MT_BA_TYPE_RECIPIENT;
      std::memcpy(ba + 14, peer, 6);
      ba[20] = tid;
      ba[21] = RST_BA_MAC_TID_MATCH;
      ba[22] = 1;
    }
    put_le<uint16_t>(ba, 12, enable ? win : 0u);
    const auto &b = r.bytes();
    if (!mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, b.data(), b.size(), true, sta_cmd_timeout_ms))
      return false;
  }
  { /* mt76_connac_mcu_sta_ba_tlv */
    StaReq r(wcid, omac);
    uint8_t *ba = r.add(STA_REC_BA, 12);
    ba[4] = tid;
    ba[5] = tx ? MT_BA_TYPE_ORIGINATOR : MT_BA_TYPE_RECIPIENT;
    ba[6] = 0; /* no A-MSDU */
    ba[7] = static_cast<uint8_t>(enable ? (1u << tid) : 0u);
    put_le<uint16_t>(ba, 8, ssn);
    put_le<uint16_t>(ba, 10, win);
    const auto &b = r.bytes();
    return mcu_send_uni(MCU_UNI_CMD_STA_REC_UPDATE, b.data(), b.size(), true, sta_cmd_timeout_ms);
  }
}
} // namespace mtk
