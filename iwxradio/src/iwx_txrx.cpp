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
/* Header length of an 802.11 frame, as net80211's ieee80211_get_hdrlen. */
size_t hdrlen_80211(const uint8_t *f, size_t len) {
  if (len < 10) return 0;
  const uint8_t type = f[0] & 0x0c;
  if (type == 0x04) { /* control */
    const uint8_t sub = f[0] & 0xf0;
    return (sub == 0xc0 || sub == 0xd0) ? 10 : 16; /* CTS/ACK : RTS etc. */
  }
  size_t h = 24;
  if ((f[1] & 0x03) == 0x03) h += 6;       /* four addresses */
  if (type == 0x08 && (f[0] & 0x80)) h += 2; /* QoS data */
  if ((f[1] & 0x80) && type == 0x08 && (f[0] & 0x80)) h += 4; /* +HTC */
  return h <= len ? h : 0;
}

uint16_t offload_header(unsigned hdrlen) {
  return static_cast<uint16_t>(((hdrlen / 2) << 8) | ((hdrlen % 4) ? (1u << 13) : 0));
}

uint8_t ofdm_plcp(unsigned mbps_x2) {
  switch (mbps_x2) {
  case 12: return 0xd;
  case 18: return 0xf;
  case 24: return 0x5;
  case 36: return 0x7;
  case 48: return 0x9;
  case 72: return 0xb;
  case 96: return 0x1;
  case 108: return 0x3;
  default: return 0;
  }
}

int ofdm_index(unsigned mbps_x2) {
  static const unsigned rates[] = {12, 18, 24, 36, 48, 72, 96, 108};
  for (int i = 0; i < 8; i++)
    if (rates[i] == mbps_x2) return i;
  return -1;
}

int cck_index(unsigned mbps_x2) {
  static const unsigned rates[] = {2, 4, 11, 22};
  for (int i = 0; i < 4; i++)
    if (rates[i] == mbps_x2) return i;
  return -1;
}

uint8_t cck_plcp(unsigned mbps_x2) {
  switch (mbps_x2) {
  case 2: return 10;
  case 4: return 20;
  case 11: return 55;
  case 22: return 110;
  default: return 0;
  }
}
} // namespace

/* ---------------------------------------------------------------- transmit */

int IwxDevice::transmit_slot(const uint8_t *frame, size_t len, const TxRate &rate, bool kick) {
  if (!_queue_enabled || _fw_error) return -1;
  return transmit_on(_dataq, frame, len, rate, false, kick);
}

void IwxDevice::kick_data() {
  if (!_queue_enabled || _fw_error) return;
  plat_fence();
  wr(IWX_HBUS_TARG_WRPTR, (_dataq.qid << 16) | _dataq.cur);
}

int IwxDevice::sta_transmit(const uint8_t *frame, size_t len, const TxRate &rate, bool encrypt) {
  if (!_sta_queue_enabled || _fw_error) return -1;
  return transmit_on(_staq, frame, len, rate, encrypt);
}

int IwxDevice::transmit_on(TxRing &ring, const uint8_t *frame, size_t len, const TxRate &rate,
                           bool encrypt, bool kick) {
  const size_t hdrlen = hdrlen_80211(frame, len);
  if (!hdrlen || len - hdrlen > kTxPayloadSlot || hdrlen > 64) return -1;
  if (ring.queued >= ring.count - 2) {
    if (&ring == &_dataq) _tx_stats.dropped_full++;
    return -1;
  }
  const unsigned idx = ring.cur & (ring.count - 1);
  auto *cmd = reinterpret_cast<iwx_device_cmd *>(ring.cmd_slot[idx].va);
  const uint64_t cmd_pa = ring.cmd_slot[idx].pa;
  cmd->hdr.cmd = IWX_TX_CMD;
  cmd->hdr.group_id = 0;
  cmd->hdr.qid = static_cast<uint8_t>(ring.qid);
  cmd->hdr.idx = static_cast<uint8_t>(idx);

  /* Rate: always fixed by us (IWX_TX_FLAGS_CMD_RATE), on the first valid
   * antenna, in the encoding the TX command version expects. */
  const uint8_t tx_ant = valid_tx_ant();
  const unsigned ant_idx = (tx_ant & 1) ? 0 : (tx_ant & 2) ? 1 : 0;
  uint32_t rnf = (1u << ant_idx) << IWX_RATE_MCS_ANT_POS;
  const uint8_t tx_ver = cmd_version(IWX_LONG_GROUP, IWX_TX_CMD);
  const bool new_format = tx_ver > 8 && tx_ver != IWX_FW_CMD_VER_UNKNOWN;
  if (rate.kind == TxRate::Vht && new_format) {
    const unsigned mcs = std::min(rate.mcs, 9u);
    rnf = (rate.nss > 1 ? IWX_RATE_MCS_ANT_AB_MSK : rnf) | IWX_RATE_MCS_VHT_MSK |
          IWX_RATE_MCS_LDPC_MSK | IWX_RATE_MCS_SGI_MSK |
          (rate.wide80 && _width >= 80 ? IWX_RATE_MCS_CHAN_WIDTH_80 : 0u) |
          (rate.nss > 1 ? IWX_RATE_MCS_NSS_MSK : 0u) | mcs;
  } else if (rate.kind == TxRate::Ht || rate.kind == TxRate::Vht) {
    const unsigned mcs = std::min(rate.mcs, 15u);
    if (mcs > 7) rnf = IWX_RATE_MCS_ANT_AB_MSK;
    if (new_format)
      rnf |= IWX_RATE_MCS_HT_MSK | (mcs > 7 ? IWX_RATE_MCS_NSS_MSK : 0u) | (mcs & 7u);
    else
      rnf |= IWX_RATE_MCS_HT_MSK_V1 | mcs;
  } else {
    unsigned r = rate.mbps_x2;
    const bool cck = cck_index(r) >= 0;
    if (cck && _channel > 14) r = 12; /* no CCK on 5 GHz */
    if (cck_index(r) >= 0) {
      rnf |= new_format ? (IWX_RATE_MCS_CCK_MSK | uint32_t(cck_index(r)))
                        : (IWX_RATE_MCS_CCK_MSK_V1 | cck_plcp(r));
    } else {
      if (ofdm_index(r) < 0) r = 12;
      rnf |= new_format ? (IWX_RATE_MCS_LEGACY_OFDM_MSK | uint32_t(ofdm_index(r))) : ofdm_plcp(r);
    }
  }

  /* TX command: version 7 (22000) or 8 (AX210 family, 16-bit flags and a
   * 32-bit offload word), the 802.11 header right behind it (iwx_tx). */
  const bool fixed = rate.kind != TxRate::Auto;
  const uint32_t txflags = (fixed ? IWX_TX_FLAGS_CMD_RATE : 0u) | (encrypt ? 0u : IWX_TX_FLAGS_ENCRYPT_DIS);
  size_t tx_size;
  if (gen3()) {
    auto *tx = reinterpret_cast<iwx_tx_cmd_gen3 *>(cmd->data);
    tx_size = sizeof(*tx);
    std::memset(tx, 0, tx_size);
    tx->len = htole16(static_cast<uint16_t>(len));
    tx->offload_assist = htole32(offload_header(static_cast<unsigned>(hdrlen)));
    tx->flags = htole16(static_cast<uint16_t>(txflags));
    tx->rate_n_flags = htole32(fixed ? rnf : 0u);
  } else {
    auto *tx = reinterpret_cast<iwx_tx_cmd_gen2 *>(cmd->data);
    tx_size = sizeof(*tx);
    std::memset(tx, 0, tx_size);
    tx->len = htole16(static_cast<uint16_t>(len));
    tx->offload_assist = htole16(offload_header(static_cast<unsigned>(hdrlen)));
    tx->flags = htole32(txflags);
    tx->rate_n_flags = htole32(fixed ? rnf : 0u);
  }
  std::memcpy(reinterpret_cast<uint8_t *>(cmd->data) + tx_size, frame, hdrlen);
  if (hdrlen % 4)
    std::memset(reinterpret_cast<uint8_t *>(cmd->data) + tx_size + hdrlen, 0, 4 - (hdrlen % 4));

  const size_t payload_len = len - hdrlen;
  uint8_t *payload = ring.payload[idx].va;
  const uint64_t payload_pa = ring.payload[idx].pa;
  if (payload_len) std::memcpy(payload, frame + hdrlen, payload_len);

  auto *desc = reinterpret_cast<iwx_tfh_tfd *>(ring.desc.va) + idx;
  std::memset(desc, 0, sizeof(*desc));
  const unsigned num_tbs = payload_len ? 3 : 2;
  desc->num_tbs = htole16(static_cast<uint16_t>(num_tbs));
  desc->tbs[0].tb_len = htole16(IWX_FIRST_TB_SIZE);
  uint64_t a = htole64(cmd_pa);
  std::memcpy(&desc->tbs[0].addr, &a, sizeof(a));
  const size_t tb1 = sizeof(iwx_cmd_header) + tx_size + hdrlen - IWX_FIRST_TB_SIZE;
  desc->tbs[1].tb_len = htole16(static_cast<uint16_t>((tb1 + 3) & ~size_t(3)));
  a = htole64(cmd_pa + IWX_FIRST_TB_SIZE);
  std::memcpy(&desc->tbs[1].addr, &a, sizeof(a));
  if (payload_len) {
    desc->tbs[2].tb_len = htole16(static_cast<uint16_t>(payload_len));
    a = htole64(payload_pa);
    std::memcpy(&desc->tbs[2].addr, &a, sizeof(a));
  }

  /* Byte count table: fetch chunks in the top bits, then dwords (22000)
   * or bytes (AX210 family) (iwx_tx_update_byte_tbl). */
  const unsigned filled = offsetof(iwx_tfh_tfd, tbs) + num_tbs * sizeof(iwx_tfh_tb);
  const unsigned chunks = howmany(filled, 64) - 1;
  if (gen3())
    reinterpret_cast<iwx_gen3_bc_tbl *>(ring.bc_tbl.va)->tfd_offset[idx] =
        htole16(static_cast<uint16_t>(len | (chunks << 14)));
  else
    reinterpret_cast<iwx_agn_scd_bc_tbl *>(ring.bc_tbl.va)->tfd_offset[idx] =
        htole16(static_cast<uint16_t>(howmany(len, 4) | (chunks << 12)));

  _tx_hist[_tx_hist_at++ % 8] = {static_cast<uint16_t>(len), static_cast<uint8_t>(hdrlen),
                                 frame[0], frame[1], frame[4], rnf, static_cast<uint8_t>(idx)};
  ring.cur = (ring.cur + 1) % wrap();
  ring.queued++;
  if (kick) {
    plat_fence();
    wr(IWX_HBUS_TARG_WRPTR, (ring.qid << 16) | ring.cur);
  }
  /* Per ring: tx_stats' done/failed come from the AWDL data ring only
   * (handle_tx_resp), so counting the station's and the A-MPDU ring's frames
   * here made "tx: N submitted" run far ahead of "done + failed" under
   * Concurrent, which read as loss (#11). The station has its own count; the
   * A-MPDU ring has agg_stats().frames. Counting only, no change to sending. */
  if (&ring == &_dataq) _tx_stats.submitted++;
  else if (&ring == &_staq) _sta_tx_submitted++;
  return static_cast<int>(idx);
}

/* ------------------------------------------------------------------ receive */

void IwxDevice::deliver_deferred() {
  _deferred_rx.drain([this](const RxFrame &frame) { if (_on_rx) _on_rx(frame); });
}

int IwxDevice::poll() {
  if (!_rx_stat) return 0;
  if (_cmd_depth == 0) deliver_deferred();
  const auto *stat = reinterpret_cast<volatile iwx_rb_status *>(_rx_stat.va);
  const auto closed = [&] {
    return static_cast<unsigned>(le16toh(stat->closed_rb_num) & 0xfff) & (IWX_RX_MQ_RING_COUNT - 1);
  };
  int handled = 0;
  /* A receive handler may send a firmware command, whose wait polls again
   * (re-entering here). So (Codex review #1 and round 2 #2/#3):
   *  - the slot is claimed before it is handled, so no buffer is handled twice;
   *  - the card's position is read afresh every round, so after a nested
   *    poll has gone ahead the outer one stops instead of running on round
   *    the ring into buffers the card has not filled;
   *  - buffers still being handled further up the stack are not given back:
   *    the card is told only about those before the oldest one in use. */
  for (unsigned hw = closed(); _rx_cur != hw && handled < int(IWX_RX_MQ_RING_COUNT); hw = closed()) {
    const unsigned idx = _rx_cur;
    _rx_cur = (_rx_cur + 1) % IWX_RX_MQ_RING_COUNT;
    _rx_inflight.push_back(idx);
    handle_rb(idx);
    _rx_inflight.pop_back();
    handled++;
  }
  if (handled) {
    /* The card wants the free index in multiples of 8 (iwx_notif_intr). */
    const unsigned frontier = _rx_inflight.empty() ? _rx_cur : _rx_inflight.front();
    const unsigned w = frontier == 0 ? IWX_RX_MQ_RING_COUNT - 1 : frontier - 1u;
    ring_rx_doorbell(w & ~7u);
  }
  return handled;
}

void IwxDevice::handle_rb(unsigned index) {
  /* The card fills the free buffers in order and closes them in order, so
   * slot `index` holds buffer `index`, as itlwm's iwx_notif_intr assumes. */
  uint8_t *buf = _rx_bufs[index].va;
  const size_t minsz = sizeof(uint32_t) + sizeof(iwx_cmd_header);
  size_t offset = 0;
  while (offset + minsz < _rx_buf_bytes) {
    const auto *pkt = reinterpret_cast<const iwx_rx_packet *>(buf + offset);
    const int qid = pkt->hdr.qid & ~0x80;
    if ((qid == 0 && pkt->hdr.idx == 0 && pkt->hdr.cmd == 0 && pkt->hdr.group_id == 0) ||
        pkt->len_n_flags == htole32(IWX_FH_RSCSR_FRAME_INVALID))
      break;
    const size_t len = sizeof(pkt->len_n_flags) + iwx_rx_packet_len(pkt);
    if (len < minsz || len > _rx_buf_bytes - offset) break;
    handle_packet(buf + offset, len);
    offset += roundup(len, IWX_FH_RSCSR_FRAME_ALIGN);
    if (gen3()) break; /* one packet per buffer on the AX210 family (iwx_rx_pkt) */
  }
  /* Clear only the consumed portion + next header so a stale buffer never
   * parses twice without zeroing unused tail bytes on every 8 KiB slot. */
  const size_t clear_bytes = std::min<size_t>(offset + minsz + IWX_FH_RSCSR_FRAME_ALIGN, _rx_buf_bytes);
  std::memset(_rx_bufs[index].va, 0, clear_bytes);
  post_rx_buf(index);
}

void IwxDevice::post_rx_buf(unsigned index) {
  if (gen3()) {
    auto *bd = reinterpret_cast<iwx_rx_transfer_desc *>(_rx_free.va) + index;
    bd->addr = htole64(_rx_bufs[index].pa);
    bd->rbid = htole16(static_cast<uint16_t>(index & 0x0fff));
  } else {
    reinterpret_cast<uint64_t *>(_rx_free.va)[index] = htole64(_rx_bufs[index].pa | (index & 0x0fff));
  }
}

void IwxDevice::handle_packet(uint8_t *raw, size_t len) {
  auto *pkt = reinterpret_cast<iwx_rx_packet *>(raw);
  const int qid = pkt->hdr.qid;
  const int idx = pkt->hdr.idx;
  uint32_t code = IWX_WIDE_ID(pkt->hdr.group_id, pkt->hdr.cmd);
  const size_t plen = len - sizeof(pkt->len_n_flags) - sizeof(pkt->hdr);
  uint8_t *payload = pkt->data;

  /* Narrow commands were sent in the long group; answers may come back in
   * either. */
  if (iwx_cmd_groupid(code) == IWX_LONG_GROUP && qid == IWX_DQA_CMD_QUEUE &&
      idx < int(_cmd_slots.size()) && _cmd_slots[idx].narrow)
    code = iwx_cmd_opcode(code);
  /* So may a notification with a legacy ID: Linux's notification wait
   * takes WIDE_ID(LONG_GROUP, x) for x (DEF_ID). Missing that loses
   * INIT_COMPLETE on AX210-family firmware (issue #2). */
  if ((qid & 0x80) && iwx_cmd_groupid(code) == IWX_LONG_GROUP) code = iwx_cmd_opcode(code);
  if (_trace_packets > 0) {
    _trace_packets--;
    _log("init: packet " + hex(IWX_WIDE_ID(pkt->hdr.group_id, pkt->hdr.cmd)) + " qid " + hex(uint32_t(qid)) +
         " idx " + std::to_string(idx) + " len " + std::to_string(plen));
  }

  switch (code) {
  case IWX_REPLY_RX_MPDU_CMD:
    handle_mpdu(payload, plen, (le32toh(pkt->len_n_flags) & IWX_FH_RSCSR_RADA_EN) != 0);
    break;
  case IWX_TX_CMD:
    handle_tx_resp(payload, plen, static_cast<unsigned>(idx));
    break;
  case IWX_ALIVE: {
    if (plen == sizeof(iwx_alive_resp_v4)) {
      const auto *r = reinterpret_cast<const iwx_alive_resp_v4 *>(payload);
      _alive_ok = le16toh(r->status) == IWX_ALIVE_STATUS_OK;
      _lmac_error_table = le32toh(r->lmac_data[0].dbg_ptrs.error_event_table_ptr);
      _lmac2_error_table = le32toh(r->lmac_data[1].dbg_ptrs.error_event_table_ptr);
      _umac_error_table = le32toh(r->umac_data.dbg_ptrs.error_info_addr);
    } else if (plen >= sizeof(iwx_alive_resp_v5)) {
      const auto *r = reinterpret_cast<const iwx_alive_resp_v5 *>(payload);
      _alive_ok = le16toh(r->status) == IWX_ALIVE_STATUS_OK;
      _lmac_error_table = le32toh(r->lmac_data[0].dbg_ptrs.error_event_table_ptr);
      _lmac2_error_table = le32toh(r->lmac_data[1].dbg_ptrs.error_event_table_ptr);
      _umac_error_table = le32toh(r->umac_data.dbg_ptrs.error_info_addr);
      for (int i = 0; i < 3; i++) _sku_id[i] = le32toh(r->sku_id.data[i]);
    }
    _alive_seen = true;
    break;
  }
  case IWX_WIDE_ID(IWX_REGULATORY_AND_NVM_GROUP, IWX_PNVM_INIT_COMPLETE_NTFY):
    _pnvm_done = true;
    break;
  case IWX_INIT_COMPLETE_NOTIF:
    _init_complete = true;
    break;
  case IWX_SCAN_COMPLETE_UMAC:
  case IWX_WIDE_ID(IWX_LONG_GROUP, IWX_SCAN_COMPLETE_UMAC):
    if (_scan_running) {
      const uint8_t status = plen >= sizeof(iwx_umac_scan_complete)
          ? reinterpret_cast<const iwx_umac_scan_complete *>(payload)->status : 0;
      _scan_succeeded = status == IWX_SCAN_OFFLOAD_COMPLETED;
      _scan_running = false;
      _log("scan: firmware scan done, status " + std::to_string(status));
    }
    break;
  case IWX_MCC_CHUB_UPDATE_CMD:
  case IWX_WIDE_ID(IWX_LONG_GROUP, IWX_MCC_CHUB_UPDATE_CMD):
    if (plen >= sizeof(iwx_mcc_chub_notif)) {
      const auto *n = reinterpret_cast<const iwx_mcc_chub_notif *>(payload);
      _notice_mcc = le16toh(n->mcc);
      _notice_source = n->source_id;
      _notice_pending = true; /* answered from the main loop: no commands from here */
    }
    break;
  case IWX_BA_NOTIF:
    handle_ba_notif(payload, plen);
    break;
  case IWX_REPLY_ERROR: {
    if (plen >= sizeof(iwx_error_resp)) {
      const auto *r = reinterpret_cast<const iwx_error_resp *>(payload);
      _log("firmware error " + hex(le32toh(r->error_type)) + " for command " +
           hex(r->cmd_id));
    }
    break;
  }
  default:
    /* #39/#43: a notification nothing here handles, once per ID, so a
     * Block Ack notification arriving under another group shows up. */
    if ((qid & 0x80) && _unhandled_notifs.size() < 32) {
      const uint32_t wide = IWX_WIDE_ID(pkt->hdr.group_id, pkt->hdr.cmd);
      if (std::find(_unhandled_notifs.begin(), _unhandled_notifs.end(), wide) == _unhandled_notifs.end()) {
        _unhandled_notifs.push_back(wide);
        _log("notification " + hex(wide) + " (" + std::to_string(plen) + " bytes) not handled");
      }
    }
    break;
  }

  /* A command's answer completes its slot; any answer of the right size is
   * kept for a caller that wants one. */
  if (!(qid & 0x80) && qid == IWX_DQA_CMD_QUEUE && idx < int(_cmd_slots.size())) {
    CmdSlot &slot = _cmd_slots[idx];
    if (slot.pending) {
      if (slot.want_resp && !(pkt->hdr.group_id & IWX_CMD_FAILED_MSK) && len <= IWX_CMD_RESP_MAX)
        slot.resp.assign(raw, raw + len);
      slot.pending = false;
      if (_cmdq.queued) _cmdq.queued--;
    }
  }
}

void IwxDevice::handle_mpdu(uint8_t *payload, size_t len, bool rada) {
  /* The AX210 family's descriptor is the whole union (v3); the 22000's ends after v1. */
  const size_t desc_size = gen3() ? sizeof(iwx_rx_mpdu_desc) : IWX_RX_DESC_SIZE_V1;
  if (len < desc_size) return;
  const auto *desc = reinterpret_cast<const iwx_rx_mpdu_desc *>(payload);
  if (!(le16toh(desc->status) & IWX_RX_MPDU_RES_STATUS_CRC_OK) ||
      !(le16toh(desc->status) & IWX_RX_MPDU_RES_STATUS_OVERRUN_OK))
    return;
  size_t mpdu_len = le16toh(desc->mpdu_len);
  if (mpdu_len < 10 || mpdu_len > len - desc_size) return;
  uint8_t *frame = payload + desc_size;

  /* The firmware pads two bytes after the header of some frames. */
  if (desc->mac_flags2 & IWX_RX_MPDU_MFLG2_PAD) {
    const size_t h = hdrlen_80211(frame, mpdu_len);
    if (!h || h + 2 > mpdu_len) return;
    /* The caller owns this DMA slot until every callback returns. Move only
     * the short header, keeping the payload and other packets in place. */
    std::memmove(frame + 2, frame, h);
    frame += 2;
    mpdu_len -= 2;
  }
  /* Energy is reported as a positive number of dB below zero; 0 = none. */
  const uint8_t raw_a = gen3() ? desc->v3.energy_a : desc->v1.energy_a;
  const uint8_t raw_b = gen3() ? desc->v3.energy_b : desc->v1.energy_b;
  const int ea = raw_a ? -int(raw_a) : -256;
  const int eb = raw_b ? -int(raw_b) : -256;
  const int energy = std::max(ea, eb);
  const uint8_t channel = gen3() ? desc->v3.channel : desc->v1.channel;
  const uint32_t rnf = le32toh(gen3() ? desc->v3.rate_n_flags : desc->v1.rate_n_flags);
  RxFrame f{frame, mpdu_len, static_cast<int8_t>(energy < -127 ? -127 : energy), channel, rnf,
            le16toh(desc->status), rada};
  if (_cmd_depth) {
    _deferred_rx.push(f);
    return;
  }
  if (_on_rx) _on_rx(f);
}

void IwxDevice::handle_tx_resp(const uint8_t *payload, size_t len, unsigned slot) {
  if (len < sizeof(iwx_tx_resp)) return;
  const auto *r = reinterpret_cast<const iwx_tx_resp *>(payload);
  if (r->frame_count < 1 ||
      len < sizeof(*r) + size_t(r->frame_count - 1) * sizeof(r->status) + sizeof(uint32_t))
    return;
  const unsigned queue = le16toh(r->tx_queue);
  if (_agg_queue_enabled && queue == _aggq.qid) {
    /* A-MPDU TX responses (frame_count > 1) are reclaimed by handle_ba_notif
     * (IWX_BA_NOTIF), never here, matching Linux iwlwifi and ForbiddenItlwm.
     * Single-frame completions (frame_count == 1) reclaim the ring directly. */
    if (r->frame_count > 1) {
      _agg_stats.agg_resps++;
      return;
    }
    _agg_stats.singles++;
    const uint16_t st = static_cast<uint16_t>(le16toh(r->status.status) & IWX_TX_STATUS_MSK);
    _agg_stats.last_single_rate = le32toh(r->initial_rate);
    if (st == IWX_TX_STATUS_SUCCESS || st == IWX_TX_STATUS_DIRECT_DONE) {
      _agg_stats.singles_ok++;
    } else {
      _agg_stats.singles_fail++;
      _agg_stats.last_fail_status = st;
    }
    uint32_t ssn;
    std::memcpy(&ssn, reinterpret_cast<const uint8_t *>(&r->status) + r->frame_count * sizeof(r->status),
                sizeof(ssn));
    const unsigned idx = (le32toh(ssn) & 0xfff) & (_aggq.count - 1);
    const unsigned freed = (idx + _aggq.count - _aggq.tail) % _aggq.count;
    if (freed <= _aggq.queued) {
      _aggq.tail = idx;
      _aggq.queued -= freed;
    }
    return;
  }
  if (_sta_queue_enabled && queue == _staq.qid) {
    /* The station's frames: the firmware retries them itself; only the ring
     * is reclaimed. Failures are logged, they mean the AP never acknowledged. */
    if (r->frame_count == 1) {
      const unsigned status = le16toh(r->status.status) & IWX_TX_STATUS_MSK;
      if (status != IWX_TX_STATUS_SUCCESS && status != IWX_TX_STATUS_DIRECT_DONE) {
        _sta_tx_failed++;
        if (_sta_tx_fail_logged++ < 20) {
          char b[128];
          plat_snprintf(b, sizeof(b), "station: frame not acknowledged, status 0x%04x, retries %u, rate 0x%08x",
                        le16toh(r->status.status), r->failure_frame, le32toh(r->initial_rate));
          _log(b);
        }
      } else {
        _sta_tx_acked++;
      }
    }
    uint32_t ssn;
    std::memcpy(&ssn, reinterpret_cast<const uint8_t *>(&r->status) + r->frame_count * sizeof(r->status),
                sizeof(ssn));
    const unsigned idx = (le32toh(ssn) & 0xfff) & (_staq.count - 1);
    const unsigned freed = (idx + _staq.count - _staq.tail) % _staq.count;
    if (freed <= _staq.queued) {
      _staq.tail = idx;
      _staq.queued -= freed;
    }
    return;
  }
  if (queue != _dataq.qid || !_queue_enabled) return;
  if (r->frame_count == 1) {
    const unsigned status = le16toh(r->status.status) & IWX_TX_STATUS_MSK;
    if (status == IWX_TX_STATUS_SUCCESS || status == IWX_TX_STATUS_DIRECT_DONE)
      _tx_stats.acked++;
    else {
      _tx_stats.failed++;
      if (_opt.verbose && _tx_fail_logged++ < 40) {
        char b[160];
        plat_snprintf(b, sizeof(b),
                      "tx failed: status 0x%04x, retries %u, rts fails %u, bt kills %u, rate 0x%08x, "
                      "frame_ctrl 0x%04x, bytes %u",
                      le16toh(r->status.status), r->failure_frame, r->failure_rts, r->bt_kill_count,
                      le32toh(r->initial_rate), le16toh(r->frame_ctrl), le16toh(r->byte_cnt));
        _log(b);
      }
    }
    _tx_stats.retries += r->failure_frame;
    if (_on_tx)
      _on_tx(slot, status == IWX_TX_STATUS_SUCCESS || status == IWX_TX_STATUS_DIRECT_DONE);
  }
  uint32_t ssn;
  std::memcpy(&ssn, reinterpret_cast<const uint8_t *>(&r->status) + r->frame_count * sizeof(r->status),
              sizeof(ssn));
  const unsigned idx = (le32toh(ssn) & 0xfff) & (_dataq.count - 1);
  /* Reclaim everything from the tail up to the firmware's next index. */
  const unsigned n = _dataq.count;
  const unsigned freed = (idx + n - _dataq.tail) % n;
  if (freed <= _dataq.queued) {
    _dataq.tail = idx;
    _dataq.queued -= freed;
    _tx_stats.completed += freed;
  }
}
