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

bool IwxDevice::add_rx_ba(const uint8_t peer[6], unsigned tid, uint16_t ssn, uint16_t window,
                          uint8_t token) {
  if (use_mld()) return false;
  if (tid >= 8 || !_mac_added) return false;
  if (!nic_lock()) return false;
  constexpr uint8_t kBaStation = 3; /* ForbiddenItlwm's kAwdlBaStationId */
  int err = 0;
  uint32_t status = 0;
  if (!ensure_ba_station(peer)) {
    nic_unlock();
    return false;
  }
  /* A new token is a new session with its own start: drop the old one first. */
  if (((_ba_tids >> tid) & 1) && _ba_token[tid] != token) {
    iwx_add_sta_cmd cmd{};
    cmd.sta_id = kBaStation;
    cmd.mac_id_n_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
    cmd.add_modify = IWX_STA_MODE_MODIFY;
    cmd.remove_immediate_ba_tid = static_cast<uint8_t>(tid);
    cmd.modify_mask = IWX_STA_MODIFY_REMOVE_BA_TID;
    status = IWX_ADD_STA_SUCCESS;
    send_cmd_status(IWX_ADD_STA, &cmd, sizeof(cmd), &status);
    _ba_tids &= static_cast<uint8_t>(~(1u << tid));
  }
  if (!((_ba_tids >> tid) & 1)) {
    iwx_add_sta_cmd cmd{};
    cmd.sta_id = kBaStation;
    cmd.mac_id_n_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
    cmd.add_modify = IWX_STA_MODE_MODIFY;
    cmd.add_immediate_ba_tid = static_cast<uint8_t>(tid);
    cmd.add_immediate_ba_ssn = htole16(ssn);
    cmd.rx_ba_window = htole16(window);
    cmd.modify_mask = IWX_STA_MODIFY_ADD_BA_TID;
    status = IWX_ADD_STA_SUCCESS;
    err = send_cmd_status(IWX_ADD_STA, &cmd, sizeof(cmd), &status);
    if (err || (status & IWX_ADD_STA_STATUS_MASK) != IWX_ADD_STA_SUCCESS ||
        !(status & IWX_ADD_STA_BAID_VALID_MASK)) {
      nic_unlock();
      _log("Block Ack: session refused (err " + std::to_string(err) + ", status " + hex(status) + ")");
      return false;
    }
    _ba_tids |= static_cast<uint8_t>(1u << tid);
    _ba_token[tid] = token;
    _log("Block Ack: receive session open, tid " + std::to_string(tid) + ", window " +
         std::to_string(window));
  }
  nic_unlock();
  return true;
}

/* The peer's firmware station, bound to the listener; replaces another
 * peer's (with its sessions and aggregation queue). nic_lock() held. */
bool IwxDevice::ensure_ba_station(const uint8_t peer[6]) {
  constexpr uint8_t kBaStation = 3;
  if (_ba_station && std::memcmp(_ba_peer, peer, 6) == 0) return true;
  if (_ba_station) {
    /* A new peer: the old station and its sessions go; the firmware frees
     * its queues with it (new TX API). */
    iwx_rm_sta_cmd rm{};
    rm.sta_id = kBaStation;
    send_cmd(IWX_REMOVE_STA, &rm, sizeof(rm), false, nullptr);
    _ba_station = false;
    _ba_tids = 0;
    _agg_queue_enabled = false;
    _agg_active = false;
    _aggq.queued = 0;
    _ba_epoch++;
  }
  iwx_add_sta_cmd cmd{};
  cmd.sta_id = kBaStation;
  cmd.station_type = IWX_STA_LINK;
  cmd.mac_id_n_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
  std::memcpy(cmd.addr, peer, 6);
  cmd.tid_disable_tx = htole16(0xffff);
  const bool wide = _width >= 80 && _channel > 14;
  uint32_t flags = (wide ? IWX_STA_FLG_FAT_EN_80MHZ : IWX_STA_FLG_FAT_EN_20MHZ) | IWX_STA_FLG_MIMO_EN_MIMO2;
  uint32_t mask = IWX_STA_FLG_FAT_EN_MSK | IWX_STA_FLG_MIMO_EN_MSK;
  if (_aggq.count) {
    /* As ForbiddenItlwm adds the peer for sending: the largest aggregate the
     * width allows. Only with A-MPDU sending on; the default is unchanged. */
    flags |= wide ? IWX_STA_FLG_MAX_AGG_SIZE_1024K : IWX_STA_FLG_MAX_AGG_SIZE_64K;
    mask |= IWX_STA_FLG_MAX_AGG_SIZE_MSK | IWX_STA_FLG_AGG_MPDU_DENS_MSK;
  }
  cmd.station_flags = htole32(flags);
  cmd.station_flags_msk = htole32(mask);
  uint32_t status = IWX_ADD_STA_SUCCESS;
  const int err = send_cmd_status(IWX_ADD_STA, &cmd, sizeof(cmd), &status);
  if (err || (status & IWX_ADD_STA_STATUS_MASK) != IWX_ADD_STA_SUCCESS) {
    _log("Block Ack: peer station refused (err " + std::to_string(err) + ", status " + hex(status) + ")");
    return false;
  }
  _ba_station = true;
  std::memcpy(_ba_peer, peer, 6);
  _ba_epoch++;
  return true;
}

bool IwxDevice::agg_setup(const uint8_t peer[6], bool vht80, bool mimo) {
  if (use_mld()) return false;
  if (!_aggq.count || !_mac_added) return false;
  if (!nic_lock()) return false;
  bool ok = ensure_ba_station(peer);
  if (ok && !_agg_queue_enabled) {
    const int err = enable_queue(_aggq, 3, 0);
    if (err) {
      _log("aggregate: queue refused (" + std::to_string(err) + ")");
      ok = false;
    } else {
      _agg_queue_enabled = true;
      /* Our sequence numbers follow the ring, as upstream starts them. */
      _agg_seq = static_cast<uint16_t>(_aggq.cur & 0xfff);
    }
  }
  if (ok) {
    /* Firmware rate control for the peer: VHT80 when the listener is 80 MHz,
     * two streams when both antennas can send. Intel 22000/QuZ firmware asserts
     * in UMAC (0x20101a0d on TLC_MNG_CONFIG_CMD) if HE mode is requested on a
     * LISTENER MAC context, so TX aggregation stays on VHT80 2SS MCS 4..9 SGI
     * (866.7 Mbps PHY) while --he80 enables 8 KiB RX DMA + RX A-MSDU + AWDL HE80. */
    const uint8_t ant = valid_tx_ant();
    const bool two = mimo && (ant & 3) == 3;
    const bool vht = vht80 && _channel > 14;
    const uint32_t id = iwx_cmd_id(IWX_TLC_MNG_CONFIG_CMD, IWX_DATA_PATH_GROUP, 0);
    const uint8_t ver = cmd_version(IWX_DATA_PATH_GROUP, IWX_TLC_MNG_CONFIG_CMD);

    iwx_tlc_config_cmd_v4 c{};
    c.sta_id = 3;
    c.non_ht_rates = htole16(static_cast<uint16_t>(_channel <= 14 ? 0x0fff : 0x0ff0));
    c.chains = static_cast<uint8_t>(((ant & 1) ? IWX_TLC_MNG_CHAIN_A_MSK : 0) |
                                    ((ant & 2) ? IWX_TLC_MNG_CHAIN_B_MSK : 0));
    c.mode = static_cast<uint8_t>(vht ? IWX_TLC_MNG_MODE_VHT : IWX_TLC_MNG_MODE_HT);
    /* High rates only, as ForbiddenItlwm's iwx_rs_init (MCS 4..9 VHT / 4..7 HT):
     * the peer leaves the channel often and rate control would otherwise drop
     * all the way down to MCS 0 (#4). */
    const uint16_t mcs = vht ? 0x03f0 : 0x00f0;
    c.ht_rates[IWX_TLC_NSS_1][IWX_TLC_MCS_PER_BW_80] = htole16(mcs);
    if (two) c.ht_rates[IWX_TLC_NSS_2][IWX_TLC_MCS_PER_BW_80] = htole16(mcs);
    c.max_ch_width =
        static_cast<uint8_t>(vht && _width >= 80 ? IWX_TLC_MNG_CH_WIDTH_80MHZ : IWX_TLC_MNG_CH_WIDTH_20MHZ);
    c.flags = htole16(static_cast<uint16_t>(IWX_TLC_MNG_CFG_FLAGS_LDPC_MSK |
                                            (two ? IWX_TLC_MNG_CFG_FLAGS_STBC_MSK : 0u)));
    c.sgi_ch_width_supp = static_cast<uint8_t>((1u << IWX_TLC_MNG_CH_WIDTH_20MHZ) |
                                               (1u << IWX_TLC_MNG_CH_WIDTH_40MHZ) |
                                               (1u << IWX_TLC_MNG_CH_WIDTH_80MHZ));
    _agg_he80_active = false;
    int err;
    if (ver == 4) {
      err = send_cmd(id, &c, sizeof(c), false, nullptr);
    } else {
      iwl_tlc_config_cmd_v3 v3{};
      v3.sta_id = c.sta_id;
      v3.max_ch_width = c.max_ch_width;
      v3.mode = c.mode;
      v3.chains = c.chains;
      v3.flags = c.flags;
      v3.non_ht_rates = c.non_ht_rates;
      v3.ht_rates[0][0] = c.ht_rates[0][0];
      v3.ht_rates[1][0] = c.ht_rates[1][0];
      v3.sgi_ch_width_supp = c.sgi_ch_width_supp;
      size_t sz = sizeof(v3);
      if (ver == IWX_FW_CMD_VER_UNKNOWN || ver < 3) sz -= 4;
      err = send_cmd(id, &v3, sz, false, nullptr);
    }
    if (err) _log("aggregate: rate control refused (" + std::to_string(err) + ")");
    ok = err == 0;
  }
  nic_unlock();
  return ok;
}

bool IwxDevice::agg_enable(bool on) {
  if (!_ba_station || !_agg_queue_enabled) return false;
  iwx_add_sta_cmd cmd{};
  cmd.sta_id = 3;
  cmd.mac_id_n_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
  cmd.add_modify = IWX_STA_MODE_MODIFY;
  /* iwlmvm enables aggregation for a TID by clearing its tid_disable_tx bit. */
  cmd.tid_disable_tx = htole16(static_cast<uint16_t>(on ? 0xfffe : 0xffff));
  cmd.modify_mask = IWX_STA_MODIFY_TID_DISABLE_TX;
  uint32_t status = IWX_ADD_STA_SUCCESS;
  if (!nic_lock()) return false;
  const int err = send_cmd_status(IWX_ADD_STA, &cmd, sizeof(cmd), &status);
  const bool ok = !err && (status & IWX_ADD_STA_STATUS_MASK) == IWX_ADD_STA_SUCCESS;
  /* Switch the listener MAC context atomically with the aggregation state:
   * - on: enter ForbiddenItlwm's BA listener state (AWDL BSSID, ACK rates,
   *   group-only filter, promiscuous off) BEFORE the first A-MPDU is queued.
   * - off: leave BA listener state and restore full receive filters at once
   *   so ADDBA/discovery/management frames arrive again (#4). */
  if (on && ok) {
    _agg_active = true;
    _promisc = false;
    if (_mac_added) mac_ctxt_cmd(IWX_FW_CTXT_ACTION_MODIFY);
  } else if (!on && _agg_active) {
    _agg_active = false;
    _promisc = true;
    if (_mac_added) mac_ctxt_cmd(IWX_FW_CTXT_ACTION_MODIFY);
  }
  nic_unlock();
  return ok;
}

bool IwxDevice::agg_pause(bool on) {
  if (!_ba_station) return false;
  iwx_add_sta_cmd cmd{};
  cmd.sta_id = 3;
  cmd.mac_id_n_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
  cmd.add_modify = IWX_STA_MODE_MODIFY;
  cmd.station_flags = htole32(on ? IWX_STA_FLG_DISABLE_TX : 0u);
  cmd.station_flags_msk = htole32(IWX_STA_FLG_DISABLE_TX);
  uint32_t status = IWX_ADD_STA_SUCCESS;
  if (!nic_lock()) return false;
  const int err = send_cmd_status(IWX_ADD_STA, &cmd, sizeof(cmd), &status);
  nic_unlock();
  return !err && (status & IWX_ADD_STA_STATUS_MASK) == IWX_ADD_STA_SUCCESS;
}

bool IwxDevice::agg_flush() {
  if (!_ba_station || !_agg_queue_enabled) return false;
  iwx_tx_path_flush_cmd cmd{};
  cmd.sta_id = htole32(3u);
  cmd.tid_mask = htole16(1u);
  if (!nic_lock()) return false;
  const int err = send_cmd(IWX_TXPATH_FLUSH, &cmd, sizeof(cmd), false, nullptr);
  nic_unlock();
  if (!err) {
    _aggq.tail = _aggq.cur & (_aggq.count - 1);
    _aggq.queued = 0;
    _agg_seq = static_cast<uint16_t>(_aggq.cur & 0xfff);
  }
  return err == 0;
}

int IwxDevice::transmit_agg(const uint8_t *frame, size_t len, bool kick) {
  if (!_agg_queue_enabled || _fw_error) return -1;
  TxRate rate;
  rate.kind = TxRate::Auto; /* the firmware's rate control picks */
  const int slot = transmit_on(_aggq, frame, len, rate, false, kick);
  if (slot >= 0) {
    _agg_seq = static_cast<uint16_t>((_agg_seq + 1) & 0xfff);
    _agg_stats.frames++;
  }
  return slot;
}

void IwxDevice::kick_agg() {
  if (!_agg_queue_enabled || _fw_error) return;
  plat_fence();
  wr(IWX_HBUS_TARG_WRPTR, (_aggq.qid << 16) | _aggq.cur);
}

/* Compressed Block Ack notification (new TX API): the aggregation queue's
 * progress. Frees the ring up to the index the firmware gives. */
void IwxDevice::handle_ba_notif(const uint8_t *payload, size_t len) {
  if (!_agg_queue_enabled || len < offsetof(iwx_compressed_ba_notif, tfd)) return;
  const auto *r = reinterpret_cast<const iwx_compressed_ba_notif *>(payload);
  const unsigned n = le16toh(r->tfd_cnt);
  if (len < offsetof(iwx_compressed_ba_notif, tfd) + n * sizeof(iwx_compressed_ba_tfd)) return;
  /* #39/#43: AX210 and AX201 logged "0 Block Acks" for every burst. Say
   * which queue, station and TID a notification names when none is ours,
   * so a report tells a queue mismatch from notifications never arriving. */
  bool ours = false;
  for (unsigned i = 0; i < n; i++) ours = ours || le16toh(r->tfd[i].q_num) == _aggq.qid;
  if (!ours && _ba_foreign_logged < 8) {
    _ba_foreign_logged++;
    std::string queues;
    for (unsigned i = 0; i < n && i < 4; i++) queues += (i ? "," : "") + std::to_string(le16toh(r->tfd[i].q_num));
    _log("Block Ack notice for queue(s) [" + queues + "] (ours " + std::to_string(_aggq.qid) + "), station " +
         std::to_string(r->sta_id) + ", flags " + hex(le32toh(r->flags)) + ", " + std::to_string(n) +
         " TFD entries, txed " + std::to_string(le16toh(r->txed)) + ", done " + std::to_string(le16toh(r->done)));
  }
  for (unsigned i = 0; i < n; i++) {
    const iwx_compressed_ba_tfd &t = r->tfd[i];
    if (le16toh(t.q_num) != _aggq.qid) continue;
    _agg_stats.notifs++;
    _agg_stats.txed += le16toh(r->txed);
    _agg_stats.acked += le16toh(r->done);
    _agg_stats.last_rate = le32toh(r->tx_rate);
    _agg_stats.peak_frames = std::max<uint32_t>(_agg_stats.peak_frames, le16toh(r->txed));
    const unsigned idx = le16toh(t.tfd_index) & (_aggq.count - 1);
    const unsigned freed = (idx + _aggq.count - _aggq.tail) % _aggq.count;
    if (freed <= _aggq.queued) {
      _aggq.tail = idx;
      _aggq.queued -= freed;
    }
  }
}

bool IwxDevice::remove_rx_ba(unsigned tid) {
  if (use_mld()) return true;
  if (tid >= 8 || !((_ba_tids >> tid) & 1)) return true;
  if (!nic_lock()) return false;
  iwx_add_sta_cmd cmd{};
  cmd.sta_id = 3;
  cmd.mac_id_n_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
  cmd.add_modify = IWX_STA_MODE_MODIFY;
  cmd.remove_immediate_ba_tid = static_cast<uint8_t>(tid);
  cmd.modify_mask = IWX_STA_MODIFY_REMOVE_BA_TID;
  uint32_t status = IWX_ADD_STA_SUCCESS;
  const int err = send_cmd_status(IWX_ADD_STA, &cmd, sizeof(cmd), &status);
  nic_unlock();
  _ba_tids &= static_cast<uint8_t>(~(1u << tid));
  return err == 0;
}
