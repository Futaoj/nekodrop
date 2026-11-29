// SPDX-License-Identifier: GPL-2.0-only
#include "mtk_dev.h"
#include "mtk_internal.h"
#include "../../radio_common/wifi_qos.h"
#include "tx_radiotap.h"
#include "mtk_platform.h"

#include <algorithm>
#include <cstring>

namespace mtk {
namespace {
/* Map CCK rate (in 500 kbps units: 2, 4, 11, 22) to Connac2 TX rate encoding. */
uint16_t cck_rate_val(unsigned mbps_x2) {
  const uint8_t idx = mbps_x2 >= 22 ? 3 : mbps_x2 >= 11 ? 2 : mbps_x2 >= 4 ? 1 : 0;
  return static_cast<uint16_t>(field_prep(MT_TX_RATE_MODE, MT_PHY_TYPE_CCK) |
                               field_prep(MT_TX_RATE_IDX, idx));
}

/* Map OFDM Mbps to MT76 Connac2 OFDM rate index (mt76_connac_mac.c). */
uint16_t ofdm_rate_val(unsigned mbps) {
  uint8_t idx = 0x0b; /* 6 Mbps */
  switch (mbps) {
    case 6: idx = 0x0b; break;
    case 9: idx = 0x0f; break;
    case 12: idx = 0x0a; break;
    case 18: idx = 0x0e; break;
    case 24: idx = 0x09; break;
    case 36: idx = 0x0d; break;
    case 48: idx = 0x08; break;
    case 54: idx = 0x0c; break;
    default: idx = 0x0b; break;
  }
  return static_cast<uint16_t>(field_prep(MT_TX_RATE_MODE, MT_PHY_TYPE_OFDM) |
                               field_prep(MT_TX_RATE_IDX, idx));
}

/* Map HT MCS (0..15) to MT76 Connac2 TX rate encoding (mt7915/mac.c). */
uint16_t ht_rate_val(uint8_t mcs) {
  const uint8_t m = (mcs <= 15u) ? mcs : 7u;
  const uint8_t nss_minus_1 = static_cast<uint8_t>(m >> 3); /* 0 for MCS 0..7, 1 for MCS 8..15 */
  return static_cast<uint16_t>(field_prep(MT_TX_RATE_MODE, MT_PHY_TYPE_HT) |
                               field_prep(MT_TX_RATE_NSS, nss_minus_1) |
                               field_prep(MT_TX_RATE_IDX, m));
}

/* Map VHT MCS (0..9) + NSS (1..2) to MT76 Connac2 TX rate encoding. */
uint16_t vht_rate_val(uint8_t mcs, uint8_t nss) {
  const uint8_t m = (mcs <= 9u) ? mcs : 7u;
  const uint8_t n = (nss >= 1u && nss <= 2u) ? static_cast<uint8_t>(nss - 1u) : 0u;
  return static_cast<uint16_t>(field_prep(MT_TX_RATE_MODE, MT_PHY_TYPE_VHT) |
                               field_prep(MT_TX_RATE_NSS, n) |
                               field_prep(MT_TX_RATE_IDX, m));
}
} // namespace

size_t ieee80211_hdrlen(uint16_t fc) {
  const uint16_t ftype = fc & 0x000cu;
  const uint16_t stype = fc & 0x00f0u;
  if (ftype == 0x0008u) { /* Data */
    size_t len = 24;
    if ((fc & 0x0300u) == 0x0300u) len += 6; /* ToDS & FromDS */
    if (stype & 0x0080u) len += 2;           /* QoS */
    if ((stype & 0x0080u) && (fc & 0x8000u)) len += 4; /* +HTC */
    return len;
  }
  if (ftype == 0x0000u) { /* Mgmt */
    size_t len = 24;
    if (fc & 0x8000u) len += 4;
    return len;
  }
  return stype == 0x00c0u || stype == 0x00d0u ? 10 : 16; /* CTS/ACK or another control frame */
}

bool parse_tx_radiotap(const uint8_t *buf, size_t len, const uint8_t *&frame, size_t &frame_len,
                       TxParams &params) {
  radio::TxRadiotap rt;
  if (!radio::parse_tx_radiotap(buf, len, rt) || len - rt.length < 16) return false;
  frame = buf + rt.length;
  frame_len = len - rt.length;
  params = TxParams{};
  params.rate_mbps = rt.rate_x2 ? static_cast<uint8_t>(rt.rate_x2 / 2u)
                                : ((frame[0] & 0x0cu) == 0x08u ? 24u : 6u);
  params.no_ack = rt.no_ack;
  if (rt.mcs) {
    const uint8_t known = rt.mcs[0];
    const uint8_t flags = rt.mcs[1];
    const uint8_t mcs = rt.mcs[2];
    if ((known & 0x02u) && mcs <= 15u) {
      params.is_ht = true;
      params.is_vht = false;
      params.mcs = mcs;
      if (known & 0x04u) params.sgi = (flags & 0x04u) != 0;
      if (known & 0x01u) params.bw = ((flags & 0x03u) == 1u) ? 1u : 0u;
    }
  }
  if (rt.vht) {
    const uint16_t known = read_le16(rt.vht);
    const uint8_t flags = rt.vht[2];
    const uint8_t bw_raw = rt.vht[3];
    const uint8_t mcs_nss0 = rt.vht[4];
    const uint8_t nss = static_cast<uint8_t>(mcs_nss0 & 0x0fu);
    const uint8_t mcs = static_cast<uint8_t>((mcs_nss0 >> 4) & 0x0fu);
    if (nss >= 1u && mcs <= 9u) {
      params.is_vht = true;
      params.is_ht = false;
      params.mcs = mcs;
      params.nss = (nss > 2u) ? 2u : nss;
      if (known & 0x0004u) params.sgi = (flags & 0x04u) != 0;
      if (known & 0x0040u) {
        if (bw_raw == 4u) params.bw = 2u;      /* 80 MHz */
        else if (bw_raw == 1u) params.bw = 1u; /* 40 MHz */
        else params.bw = 0u;                   /* 20 MHz */
      }
    }
  }
  return true;
}

/* --------------------------------------------------------------------------
 * Raw 802.11 TX & RX Data Path
 * -------------------------------------------------------------------------- */
uint16_t MtkDevice::tx_rate_ofdm(unsigned mbps) { return ofdm_rate_val(mbps); }
uint16_t MtkDevice::tx_rate_cck(unsigned mbps_x2) { return cck_rate_val(mbps_x2); }
uint16_t MtkDevice::tx_rate_ht(unsigned mcs) { return ht_rate_val(static_cast<uint8_t>(mcs)); }

int MtkDevice::queue_tx_frame(const uint8_t *frame, size_t len, const uint32_t txd[8], bool kick) {
  if (!_dma_running || !frame || len < 10 || len > DmaPool32::kPageBytes) return -1;

  tx_ring_reclaim(_tx_data);
  const uint32_t next = (_tx_data.head + 1) % _tx_data.count;
  if (next == _tx_data.tail) return -1;

  const uint32_t idx = _tx_data.head;
  std::memcpy(_tx_data.bufs[idx].va, frame, len);

  auto *txwi = reinterpret_cast<uint32_t *>(_tx_data.txwi[idx].va);
  std::memset(txwi, 0, MT_TXD_SIZE + sizeof(MtkHwTxp));
  std::memcpy(txwi, txd, MT_TXD_SIZE);

  auto *txp = reinterpret_cast<MtkHwTxp *>(_tx_data.txwi[idx].va + MT_TXD_SIZE);
  _tx_token = (_tx_token + 1) & 0x1fffu;
  const uint16_t token = _tx_token;
  txp->msdu_id[0] = static_cast<uint16_t>(token | MT_MSDU_ID_VALID);
  txp->ptr[0].buf0 = _tx_data.bufs[idx].pa;
  txp->ptr[0].len0 = static_cast<uint16_t>((len & MT_TXD_LEN_MASK) | MT_TXD_LEN_LAST);

  MtkDesc *d = _tx_data.descs();
  d[idx].buf0 = _tx_data.txwi[idx].pa;
  d[idx].buf1 = 0;
  d[idx].info = 0;
  plat::mem_barrier();
  d[idx].ctrl = field_prep(MT_DMA_CTL_SD_LEN0, static_cast<uint32_t>(MT_TXD_SIZE + sizeof(MtkHwTxp))) |
                MT_DMA_CTL_LAST_SEC0;
  plat::mem_barrier();

  _tx_data.head = next;
  if (kick) {
    wr(_tx_data.reg_base + 0x8, _tx_data.head);
    _tx_pending_kick = false;
  } else {
    _tx_pending_kick = true;
  }
  return static_cast<int>(token);
}

int MtkDevice::transmit_raw(const uint8_t *frame, size_t len, uint16_t rate_val, uint8_t omac,
                            bool no_ack, bool force_altx) {
  if (is_mt7925()) return mt7925_transmit_raw(frame, len, rate_val, omac, no_ack, force_altx);
  if (!_dma_running || !frame || len < 10 || len > DmaPool32::kPageBytes) return -1;
  const uint16_t fc = static_cast<uint16_t>(frame[0] | (frame[1] << 8));
  const uint8_t fc_type = static_cast<uint8_t>((fc >> 2) & 0x3u);
  const uint8_t fc_stype = static_cast<uint8_t>((fc >> 4) & 0xfu);
  const bool multicast = (frame[4] & 1u) != 0;
  const bool eff_no_ack = no_ack || multicast;
  const size_t hdr_len = ieee80211_hdrlen(fc);
  if (len < hdr_len) return -1;
  const bool is_qos_data = (frame[0] & 0xfcu) == 0x88u;
  const uint8_t tid =
      (is_qos_data && len >= hdr_len) ? static_cast<uint8_t>(frame[wifi::qos_offset(frame)] & 0x07u) : 0u;
  const uint32_t q_idx = (force_altx || fc_type == 0 || multicast) ? MT_LMAC_ALTX0 : MT_LMAC_AC00;

  uint32_t txd[8] = {};
  txd[0] = field_prep(MT_TXD0_TX_BYTES, static_cast<uint32_t>(len + MT_TXD_SIZE)) |
           field_prep(MT_TXD0_PKT_FMT, MT_TX_TYPE_CT) |
           field_prep(MT_TXD0_Q_IDX, q_idx);
  txd[1] = MT_TXD1_LONG_FORMAT |
           field_prep(MT_TXD1_WLAN_IDX, 0u) |
           field_prep(MT_TXD1_OWN_MAC, omac) |
           field_prep(MT_TXD1_TID, tid) |
           field_prep(MT_TXD1_HDR_FORMAT, MT_HDR_FORMAT_802_11) |
           field_prep(MT_TXD1_HDR_INFO, static_cast<uint32_t>(hdr_len / 2));
  txd[2] = field_prep(MT_TXD2_FRAME_TYPE, fc_type) |
           field_prep(MT_TXD2_SUB_TYPE, fc_stype) |
           field_prep(MT_TXD2_MULTICAST, multicast ? 1u : 0u) |
           MT_TXD2_FIX_RATE | MT_TXD2_HTC_VLD;
  txd[3] = field_prep(MT_TXD3_REM_TX_COUNT, eff_no_ack ? 1u : 15u) |
           MT_TXD3_BA_DISABLE |
           (eff_no_ack ? MT_TXD3_NO_ACK : 0u);
  if (fc_type != 1 && len >= 24) {
    const uint16_t sc = static_cast<uint16_t>(frame[22] | (frame[23] << 8));
    txd[3] |= MT_TXD3_SN_VALID | field_prep(MT_TXD3_SEQ, (sc >> 4) & 0xfffu);
  }
  txd[6] = MT_TXD6_FIXED_BW | field_prep(MT_TXD6_TX_RATE, rate_val);
  txd[7] = field_prep(MT_TXD7_TYPE, fc_type) |
           field_prep(MT_TXD7_SUB_TYPE, fc_stype) |
           field_prep(MT_TXD7_SPE_IDX, 24u);
  return queue_tx_frame(frame, len, txd, true);
}

int MtkDevice::transmit_sta(const uint8_t *frame, size_t len, uint8_t wcid, uint8_t omac) {
  if (is_mt7925()) return mt7925_transmit_sta(frame, len, wcid, omac);
  if (!_dma_running || !frame || len < 26 || len > DmaPool32::kPageBytes) return -1;
  const uint16_t fc = static_cast<uint16_t>(frame[0] | (frame[1] << 8));
  const uint8_t fc_type = static_cast<uint8_t>((fc >> 2) & 0x3u);
  const uint8_t fc_stype = static_cast<uint8_t>((fc >> 4) & 0xfu);
  const size_t hdr_len = ieee80211_hdrlen(fc);
  if (fc_type != 2 || !(fc_stype & 8u) || len < hdr_len) return -1;
  const uint8_t tid = static_cast<uint8_t>(frame[wifi::qos_offset(frame)] & 0x07u);
  const uint16_t sc = static_cast<uint16_t>(frame[22] | (frame[23] << 8));

  uint32_t txd[8] = {};
  txd[0] = field_prep(MT_TXD0_TX_BYTES, static_cast<uint32_t>(len + MT_TXD_SIZE)) |
           field_prep(MT_TXD0_PKT_FMT, MT_TX_TYPE_CT) |
           field_prep(MT_TXD0_Q_IDX, MT_LMAC_AC00);
  txd[1] = MT_TXD1_LONG_FORMAT |
           field_prep(MT_TXD1_WLAN_IDX, wcid) |
           field_prep(MT_TXD1_OWN_MAC, omac) |
           field_prep(MT_TXD1_TID, tid) |
           field_prep(MT_TXD1_HDR_FORMAT, MT_HDR_FORMAT_802_11) |
           field_prep(MT_TXD1_HDR_INFO, static_cast<uint32_t>(hdr_len / 2));
  txd[2] = field_prep(MT_TXD2_FRAME_TYPE, fc_type) |
           field_prep(MT_TXD2_SUB_TYPE, fc_stype);
  /* Firmware rate control picks rate from STA record; keep TX BA disabled for the AP. */
  txd[3] = field_prep(MT_TXD3_REM_TX_COUNT, 15u) |
           MT_TXD3_BA_DISABLE | MT_TXD3_SN_VALID |
           field_prep(MT_TXD3_SEQ, (sc >> 4) & 0xfffu);
  txd[7] = field_prep(MT_TXD7_TYPE, fc_type) |
           field_prep(MT_TXD7_SUB_TYPE, fc_stype) |
           field_prep(MT_TXD7_SPE_IDX, 24u);
  return queue_tx_frame(frame, len, txd, true);
}

bool MtkDevice::transmit(const uint8_t *frame, size_t len, unsigned rate_mbps, bool kick) {
  TxParams params{};
  params.is_ht = false;
  params.rate_mbps = static_cast<uint8_t>(rate_mbps);
  return transmit(frame, len, params, kick);
}

void MtkDevice::kick_tx() {
  if (is_mt7925()) {
    mt7925_flush_awdl_tx();
    _tx_pending_kick = false;
    return;
  }
  if (_dma_running && _tx_pending_kick) {
    wr(_tx_data.reg_base + 0x8, _tx_data.head);
    _tx_pending_kick = false;
  }
}

bool MtkDevice::transmit(const uint8_t *frame, size_t len, const TxParams &params, bool kick) {
  if (is_mt7925()) return mt7925_transmit_awdl(frame, len, params, kick);
  if (!_dma_running || !frame || len < 16 || len > DmaPool32::kPageBytes) return false;

  /* Configure hardware RX Block Ack before transmitting ADDBA Response / DELBA. */
  snoop_tx_ba(frame, len);

  tx_ring_reclaim(_tx_data);
  const uint32_t next = (_tx_data.head + 1) % _tx_data.count;
  if (next == _tx_data.tail) return false;

  const uint32_t idx = _tx_data.head;
  std::memcpy(_tx_data.bufs[idx].va, frame, len);

  const uint16_t fc = static_cast<uint16_t>(frame[0] | (frame[1] << 8));
  const uint16_t sc = len >= 24 ? static_cast<uint16_t>(frame[22] | (frame[23] << 8)) : 0;
  const uint8_t fc_type = static_cast<uint8_t>((fc >> 2) & 0x3u);
  const uint8_t fc_stype = static_cast<uint8_t>((fc >> 4) & 0xfu);
  const bool multicast = (frame[4] & 1u) != 0;
  const bool no_ack = multicast || params.no_ack;
  const size_t hdr_len = ieee80211_hdrlen(fc);
  if (len < hdr_len) return false;
  const bool is_qos_data = (frame[0] & 0xfcu) == 0x88u;
  const uint8_t tid =
      (is_qos_data && len >= hdr_len) ? static_cast<uint8_t>(frame[wifi::qos_offset(frame)] & 0x07u) : 0u;
  uint32_t wlan_idx = 0;
  bool use_tx_ba = false;
  bool use_fw_ra = false;
  if (is_qos_data && !multicast && !no_ack) {
    /* Register the peer WTBL entry on first unicast QoS Data frame so Connac2
     * firmware Rate Adaptation (HE80/VHT80 2SS with automatic fallback on
     * retries) drives TX instead of a fragile fixed rate on broadcast WCID 0 (#56, #66). */
    const int peer_wcid = get_or_add_peer_wcid(frame + 4);
    if (peer_wcid > 0) {
      wlan_idx = static_cast<uint32_t>(peer_wcid);
      use_fw_ra = true;
      use_tx_ba = _peers[peer_wcid].tx_ba_active[tid];
    }
  }

  auto *txwi = reinterpret_cast<uint32_t *>(_tx_data.txwi[idx].va);
  std::memset(txwi, 0, MT_TXD_SIZE + sizeof(MtkHwTxp));

  const uint32_t q_idx = (fc_type == 0) ? MT_LMAC_ALTX0 : MT_LMAC_AC00;
  txwi[0] = field_prep(MT_TXD0_TX_BYTES, static_cast<uint32_t>(len + MT_TXD_SIZE)) |
            field_prep(MT_TXD0_PKT_FMT, MT_TX_TYPE_CT) |
            field_prep(MT_TXD0_Q_IDX, q_idx);
  txwi[1] = MT_TXD1_LONG_FORMAT |
            field_prep(MT_TXD1_WLAN_IDX, wlan_idx) |
            field_prep(MT_TXD1_OWN_MAC, 0) |
            field_prep(MT_TXD1_TID, tid) |
            field_prep(MT_TXD1_HDR_FORMAT, MT_HDR_FORMAT_802_11) |
            field_prep(MT_TXD1_HDR_INFO, static_cast<uint32_t>(hdr_len / 2));
  txwi[2] = field_prep(MT_TXD2_FRAME_TYPE, fc_type) |
            field_prep(MT_TXD2_SUB_TYPE, fc_stype) |
            field_prep(MT_TXD2_MULTICAST, multicast ? 1u : 0u) |
            (use_fw_ra ? 0u : (MT_TXD2_FIX_RATE | MT_TXD2_HTC_VLD));
  txwi[3] = field_prep(MT_TXD3_REM_TX_COUNT, no_ack ? 1u : 15u) |
            (use_tx_ba ? 0u : MT_TXD3_BA_DISABLE) | MT_TXD3_SN_VALID |
            field_prep(MT_TXD3_SEQ, (sc >> 4) & 0xfffu) |
            (no_ack ? MT_TXD3_NO_ACK : 0u);
  if (use_fw_ra) {
    /* Let Connac2 firmware RA select HE80/VHT80 2SS MCS with automatic fallback. */
    txwi[6] = 0;
  } else if (params.is_vht) {
    txwi[6] = MT_TXD6_FIXED_BW | MT_TXD6_LDPC |
              field_prep(MT_TXD6_BW, params.bw) |
              field_prep(MT_TXD6_SGI, params.sgi ? 1u : 0u) |
              field_prep(MT_TXD6_TX_RATE, vht_rate_val(params.mcs, params.nss));
  } else if (params.is_ht) {
    txwi[6] = MT_TXD6_FIXED_BW | MT_TXD6_LDPC |
              field_prep(MT_TXD6_BW, params.bw) |
              field_prep(MT_TXD6_SGI, params.sgi ? 1u : 0u) |
              field_prep(MT_TXD6_TX_RATE, ht_rate_val(params.mcs));
  } else {
    txwi[6] = MT_TXD6_FIXED_BW |
              field_prep(MT_TXD6_TX_RATE, ofdm_rate_val(params.rate_mbps));
  }
  txwi[7] = field_prep(MT_TXD7_TYPE, fc_type) |
            field_prep(MT_TXD7_SUB_TYPE, fc_stype) |
            field_prep(MT_TXD7_SPE_IDX, 24u);

  auto *txp = reinterpret_cast<MtkHwTxp *>(_tx_data.txwi[idx].va + MT_TXD_SIZE);
  _tx_token = (_tx_token + 1) & 0x1fffu;
  txp->msdu_id[0] = static_cast<uint16_t>(_tx_token | MT_MSDU_ID_VALID);
  txp->ptr[0].buf0 = _tx_data.bufs[idx].pa;
  txp->ptr[0].len0 = static_cast<uint16_t>((len & MT_TXD_LEN_MASK) | MT_TXD_LEN_LAST);

  MtkDesc *d = _tx_data.descs();
  d[idx].buf0 = _tx_data.txwi[idx].pa;
  d[idx].buf1 = 0;
  d[idx].info = 0;
  plat::mem_barrier();
  d[idx].ctrl = field_prep(MT_DMA_CTL_SD_LEN0, static_cast<uint32_t>(MT_TXD_SIZE + sizeof(MtkHwTxp))) |
                MT_DMA_CTL_LAST_SEC0;
  plat::mem_barrier();

  _tx_data.head = next;
  if (kick) {
    wr(_tx_data.reg_base + 0x8, _tx_data.head);
    _tx_pending_kick = false;
  } else {
    _tx_pending_kick = true;
  }
  return true;
}

bool MtkDevice::parse_rx_packet(const uint8_t *buf, size_t len, RxFrame &out) {
  if (len < 24) return false;
  const auto *rxd = reinterpret_cast<const uint32_t *>(buf);
  const uint32_t rxd0 = rxd[0];
  const uint32_t rxd1 = rxd[1];
  const uint32_t rxd2 = rxd[2];
  const uint32_t rxd3 = rxd[3];

  uint32_t pkt_type = field_get(MT_RXD0_PKT_TYPE, rxd0);
  const uint32_t pkt_flag = field_get(MT_RXD0_PKT_FLAG, rxd0);
  if (pkt_type == PKT_TYPE_RX_EVENT && pkt_flag == 0x1) {
    pkt_type = PKT_TYPE_NORMAL_MCU;
  }
  if (pkt_type != PKT_TYPE_NORMAL && pkt_type != PKT_TYPE_NORMAL_MCU) return false;
  if (rxd1 & MT_RXD1_NORMAL_FCS_ERR) return false;
  if (rxd2 & (MT_RXD2_NORMAL_AMSDU_ERR | MT_RXD2_NORMAL_MAX_LEN_ERROR | MT_RXD2_NORMAL_HDR_TRANS))
    return false;

  const uint32_t total_len = field_get(MT_RXD0_LENGTH, rxd0);
  if (total_len > len) return false;

  size_t ofs = 6 * 4; /* 24-byte base RXD */
  if (rxd1 & MT_RXD1_NORMAL_GROUP_4) ofs += 4 * 4;
  if (rxd1 & MT_RXD1_NORMAL_GROUP_1) ofs += 4 * 4;
  if (rxd1 & MT_RXD1_NORMAL_GROUP_2) ofs += 2 * 4;

  int8_t dbm = -127;
  if (rxd1 & MT_RXD1_NORMAL_GROUP_3) {
    if (ofs + 8 > total_len) return false;
    const auto *rxv = reinterpret_cast<const uint32_t *>(buf + ofs);
    uint32_t v1 = rxv[1];
    ofs += 2 * 4;
    if (rxd1 & MT_RXD1_NORMAL_GROUP_5) {
      if (ofs + 18 * 4 > total_len) return false;
      v1 = *reinterpret_cast<const uint32_t *>(buf + ofs + 6 * 4);
      ofs += 18 * 4;
    }
    const int rcpi0 = static_cast<int>(field_get(MT_PRXV_RCPI0, v1));
    if (rcpi0 > 0) dbm = static_cast<int8_t>((rcpi0 - 220) / 2);
  }

  const uint32_t remove_pad = field_get(MT_RXD2_NORMAL_HDR_OFFSET, rxd2);
  ofs += 2 * remove_pad;
  if (ofs >= total_len) return false;

  const uint8_t *frame_ptr = buf + ofs;
  size_t frame_len = total_len - ofs;
  if (frame_len < 16) return false;

  /* Connac2 raw A-MSDU frames without header translation carry 2 bytes of
   * padding immediately after the 802.11 header (Linux mt7921_mac_fill_rx). */
  if (field_get(MT_RXD4_NORMAL_PAYLOAD_FORMAT, rxd[4]) != 0) {
    const uint16_t fc = read_le16(frame_ptr);
    const size_t hlen = ieee80211_hdrlen(fc);
    if (hlen >= 24 && hlen + 2 <= frame_len) {
      _rx_unpad_buf.resize(frame_len - 2);
      std::memcpy(_rx_unpad_buf.data(), frame_ptr, hlen);
      std::memcpy(_rx_unpad_buf.data() + hlen, frame_ptr + hlen + 2, frame_len - hlen - 2);
      frame_ptr = _rx_unpad_buf.data();
      frame_len -= 2;
    }
  }

  out.data = frame_ptr;
  out.len = frame_len;
  out.dbm = dbm;
  out.channel = static_cast<uint8_t>(field_get(MT_RXD3_NORMAL_CH_FREQ, rxd3));
  if (out.channel == 0) out.channel = _channel;
  return out.len >= 16;
}

void MtkDevice::handle_tx_free(const uint8_t *data, size_t len) { /* mt7921_mac_tx_free */
  if (len < 8) return;
  uint32_t rxd0 = 0;
  std::memcpy(&rxd0, data, sizeof(rxd0));
  unsigned count = static_cast<unsigned>(field_get(MT_TX_FREE_MSDU_CNT, rxd0));
  const auto *info = reinterpret_cast<const uint32_t *>(data + 8);
  const size_t entries = (len - 8) / 4;
  for (unsigned i = 0; i < count && i < entries; i++) {
    const uint32_t v = info[i];
    if (v & MT_TX_FREE_PAIR) {
      count++;
      continue;
    }
    const unsigned msdu = static_cast<unsigned>(field_get(MT_TX_FREE_MSDU_ID, v));
    const unsigned stat = static_cast<unsigned>(field_get(MT_TX_FREE_STATUS, v));
    const unsigned tries = static_cast<unsigned>(field_get(MT_TX_FREE_COUNT, v));
    if (_on_tx_status) _on_tx_status(msdu, stat == 0, tries);
  }
}

void MtkDevice::handle_rx_meta(const uint8_t *buf, size_t len) {
  if (len < 8) return;
  uint32_t rxd0 = 0;
  std::memcpy(&rxd0, buf, sizeof(rxd0));
  const uint32_t pkt_type = field_get(MT_RXD0_PKT_TYPE, rxd0);
  if (pkt_type == PKT_TYPE_TXRX_NOTIFY) {
    handle_tx_free(buf, len);
  } else if (pkt_type == PKT_TYPE_RX_EVENT && len >= sizeof(MtkMcuRxd)) {
    const auto *rxd = reinterpret_cast<const MtkMcuRxd *>(buf);
    if (rxd->eid == 0xf0u) {
      const std::string text(reinterpret_cast<const char *>(buf) + sizeof(MtkMcuRxd),
                             len - sizeof(MtkMcuRxd));
      if (text.find("ASSERT") != std::string::npos) {
        log("WARNING: firmware coredump ASSERT: " + text.substr(0, 120));
      }
    }
  }
}

size_t MtkDevice::poll(const RxHandler &on_rx) {
  if (is_mt7925()) return mt7925_poll(on_rx);
  if (!_dma_running) return 0;

  size_t count = 0;
  auto deliver = [&](const RxFrame &f) {
    snoop_rx_ba(f.data, f.len);
    if (on_rx) on_rx(f);
    count++;
  };
  // A callback may start another MCU command and enqueue more frames. Leave
  // those for the next poll rather than iterating an expanding queue.
  if (!_deferred_rx.empty()) {
    std::deque<DeferredRx> deferred;
    deferred.swap(_deferred_rx);
    for (auto &f : deferred) {
      f.info.data = f.frame.data();
      deliver(f.info);
    }
  }
  auto drain_rx = [&](Ring &ring) {
    int uncommited = 0;
    for (int budget = 0; budget < 256; budget++) {
      if (!rx_ring_pop(ring, _rx_pkt_buf, false)) break;
      uncommited++;
      if (uncommited >= 32) {
        rx_ring_commit(ring);
        uncommited = 0;
      }
      RxFrame f;
      if (parse_rx_packet(_rx_pkt_buf.data(), _rx_pkt_buf.size(), f)) {
        deliver(f);
      } else {
        handle_rx_meta(_rx_pkt_buf.data(), _rx_pkt_buf.size());
      }
    }
    if (uncommited > 0) rx_ring_commit(ring);
  };
  /* Ring 0 usually carries async events and TX-free reports. */
  drain_rx(_rx_mcu);
  tx_ring_reclaim(_tx_data);
  /* MT7921/MT7922 delivers 802.11 frames on both RX ring 2 (data) and ring 4 (MCU/mgmt). */
  drain_rx(_rx_data);
  drain_rx(_rx_mcu_wa);
  return count;
}
} // namespace mtk
