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
const uint8_t kNvmChannels[] = {
    1,   2,   3,   4,   5,   6,   7,   8,   9,   10,  11,  12,  13,  14,  36,  40,
    44,  48,  52,  56,  60,  64,  68,  72,  76,  80,  84,  88,  92,  96,  100, 104,
    108, 112, 116, 120, 124, 128, 132, 136, 140, 144, 149, 153, 157, 161, 165, 169,
    173, 177, 181};
} // namespace

uint8_t IwxDevice::valid_tx_ant() const {
  uint8_t ant = static_cast<uint8_t>((_fw.phy_config & IWX_FW_PHY_CFG_TX_CHAIN) >> IWX_FW_PHY_CFG_TX_CHAIN_POS);
  if (_nvm_tx_ant) ant &= _nvm_tx_ant;
  return ant;
}

uint8_t IwxDevice::valid_rx_ant() const {
  uint8_t ant = static_cast<uint8_t>((_fw.phy_config & IWX_FW_PHY_CFG_RX_CHAIN) >> IWX_FW_PHY_CFG_RX_CHAIN_POS);
  if (_nvm_rx_ant) ant &= _nvm_rx_ant;
  return ant;
}

int IwxDevice::nvm_get() {
  iwx_nvm_get_info cmd{};
  std::vector<uint8_t> resp;
  const bool v4 = _fw.has_api(IWX_UCODE_TLV_API_REGULATORY_NVM_INFO);
  const int err = send_cmd(IWX_WIDE_ID(IWX_REGULATORY_AND_NVM_GROUP, IWX_NVM_GET_INFO), &cmd,
                           sizeof(cmd), true, &resp);
  if (err) return err;
  const auto *pkt = reinterpret_cast<const iwx_rx_packet *>(resp.data());
  const size_t want = v4 ? sizeof(iwx_nvm_get_info_rsp) : sizeof(iwx_nvm_get_info_rsp_v3);
  if (iwx_rx_packet_payload_len(pkt) != want) return EIO;
  const auto *rsp = reinterpret_cast<const iwx_nvm_get_info_rsp *>(pkt->data);
  _nvm_tx_ant = static_cast<uint8_t>(le32toh(rsp->phy_sku.tx_chains));
  _nvm_rx_ant = static_cast<uint8_t>(le32toh(rsp->phy_sku.rx_chains));
  _lar_enabled = le32toh(rsp->regulatory.lar_enabled) && _fw.has_capa(IWX_UCODE_TLV_CAPA_LAR_SUPPORT);

  /* The MAC address strapped by the platform (iwx_set_mac_addr_from_csr). */
  const uint32_t addr_base = bz() ? IWX_CSR_ADDR_BASE_BZ : IWX_CSR_ADDR_BASE;
  const uint32_t a0 = rd(addr_base + 8), a1 = rd(addr_base + 12);
  _hw_addr = {uint8_t(a0 >> 24), uint8_t(a0 >> 16), uint8_t(a0 >> 8), uint8_t(a0),
              uint8_t(a1 >> 24), uint8_t(a1 >> 16)};
  if ((_hw_addr[0] & 1) || std::all_of(_hw_addr.begin(), _hw_addr.end(), [](uint8_t b) { return b == 0; })) {
    const uint32_t b0 = rd(addr_base), b1 = rd(addr_base + 4);
    _hw_addr = {uint8_t(b0 >> 24), uint8_t(b0 >> 16), uint8_t(b0 >> 8), uint8_t(b0),
                uint8_t(b1 >> 24), uint8_t(b1 >> 16)};
  }
  char line[160];
  plat_snprintf(line, sizeof(line),
                "NVM: tx antennas 0x%x, rx antennas 0x%x, LAR %s, address %02x:%02x:%02x:%02x:%02x:%02x",
                valid_tx_ant(), valid_rx_ant(), _lar_enabled ? "on" : "off", _hw_addr[0],
                _hw_addr[1], _hw_addr[2], _hw_addr[3], _hw_addr[4], _hw_addr[5]);
  _log(line);
  return 0;
}

int IwxDevice::update_mcc(const std::string &alpha2, int source, std::string *got) {
  iwx_mcc_update_cmd cmd{};
  const char c0 = alpha2.size() > 0 ? alpha2[0] : 'Z', c1 = alpha2.size() > 1 ? alpha2[1] : 'Z';
  cmd.mcc = htole16(static_cast<uint16_t>(c0 << 8 | c1));
  if (source >= 0)
    cmd.source_id = static_cast<uint8_t>(source);
  else if (_fw.has_api(IWX_UCODE_TLV_API_WIFI_MCC_UPDATE) || _fw.has_capa(IWX_UCODE_TLV_CAPA_LAR_MULTI_MCC))
    cmd.source_id = (c0 == 'Z' && c1 == 'Z') ? IWX_MCC_SOURCE_GET_CURRENT : IWX_MCC_SOURCE_ME;
  else
    cmd.source_id = IWX_MCC_SOURCE_OLD_FW;
  std::vector<uint8_t> resp;
  const int err = send_cmd(IWX_MCC_UPDATE_CMD, &cmd, sizeof(cmd), true, &resp);
  if (err) return err;
  const auto *pkt = reinterpret_cast<const iwx_rx_packet *>(resp.data());
  if (pkt->hdr.group_id & IWX_CMD_FAILED_MSK) return EIO;
  const size_t plen = iwx_rx_packet_payload_len(pkt);
  const uint8_t mcc_notif_ver = _fw.notif_version(IWX_LONG_GROUP, IWX_MCC_UPDATE_CMD);
  const bool v8 = bz() && mcc_notif_ver != IWX_FW_CMD_VER_UNKNOWN && mcc_notif_ver >= 8;
  uint32_t status = 0, n = 0;
  uint16_t mcc = 0;
  uint8_t resp_source = 0;
  const uint32_t *channels = nullptr;
  if (v8) {
    if (plen < sizeof(iwx_mcc_update_resp_v8)) return EIO;
    const auto *r = reinterpret_cast<const iwx_mcc_update_resp_v8 *>(pkt->data);
    n = le32toh(r->n_channels);
    if (plen != sizeof(*r) + n * sizeof(uint32_t)) return EIO;
    status = le32toh(r->status);
    mcc = le16toh(r->mcc);
    resp_source = r->source_id;
    channels = r->channels;
  } else {
    if (plen < sizeof(iwx_mcc_update_resp)) return EIO;
    const auto *r = reinterpret_cast<const iwx_mcc_update_resp *>(pkt->data);
    n = le32toh(r->n_channels);
    if (plen != sizeof(*r) + n * sizeof(uint32_t)) return EIO;
    status = le32toh(r->status);
    mcc = le16toh(r->mcc);
    resp_source = r->source_id;
    channels = r->channels;
  }
  const std::string domain{char(mcc >> 8), char(mcc & 0xff)};
  if (got) *got = domain;
  _current_mcc = domain; /* what the firmware holds now, refused or not (current_country) */
  std::string summary = "regulatory: asked " + alpha2 + " (source " + std::to_string(cmd.source_id) +
                        "), firmware says " + domain + " (source " + std::to_string(resp_source) +
                        ", status " + std::to_string(status) + "):";
  for (uint32_t i = 0; i < n && i < nitems(kNvmChannels); i++) {
    const uint8_t ch = kNvmChannels[i];
    if (ch != 6 && ch != 36 && ch != 44 && ch != 149) continue;
    const uint32_t flags = le32toh(channels[i]);
    _chan_flags[ch] = flags;
    summary += " ch" + std::to_string(ch) + "=" +
               (!(flags & IWX_NVM_CHANNEL_VALID) ? "off"
                : (flags & IWX_NVM_CHANNEL_ACTIVE) ? "active"
                                                    : "passive") +
               ((flags & IWX_NVM_CHANNEL_80MHZ) ? "/80" : "");
  }
  _log(summary);
  return 0;
}

bool IwxDevice::answer_country_notice(std::string *got) {
  if (!_notice_pending) return false;
  _notice_pending = false;
  const uint16_t mcc = _notice_mcc;
  const uint8_t source = _notice_source;
  const std::string alpha2{char(mcc >> 8), char(mcc & 0xff)};
  const bool letters = alpha2[0] >= 'A' && alpha2[0] <= 'Z' && alpha2[1] >= 'A' && alpha2[1] <= 'Z';
  const bool world = alpha2 == "00" || alpha2 == "ZZ";
  _log("regulatory: firmware notice " + (letters || world ? alpha2 : hex(uint32_t(mcc))) + " (source " +
       std::to_string(source) + ")");
  /* The firmware repeats its notice; each country and source is answered once.
   * A withdrawal ("00") is answered too, so the channel map never stays more
   * permissive than the firmware. */
  if (!_lar_enabled || (!letters && !world) || (mcc == _answered_mcc && source == _answered_source)) return false;
  if (!nic_lock()) return false;
  std::string now;
  const int err = update_mcc(alpha2, source, &now);
  nic_unlock();
  if (err) return false;
  _answered_mcc = mcc;
  _answered_source = source;
  if (got) *got = now;
  return true;
}

bool IwxDevice::set_promiscuous(bool on) {
  if (on == _promisc) return true;
  _promisc = on;
  if (!_mac_added) return true;
  if (!nic_lock()) return false;
  const int err = use_mld() ? mld_mac_cmd(IWX_FW_CTXT_ACTION_MODIFY) : mac_ctxt_cmd(IWX_FW_CTXT_ACTION_MODIFY);
  nic_unlock();
  if (err) _log("promiscuous change failed (" + std::to_string(err) + ")");
  return err == 0;
}

bool IwxDevice::set_country(const std::string &alpha2) {
  if (!_lar_enabled || alpha2.size() != 2) return false;
  if (!nic_lock()) return false;
  /* As ForbiddenItlwm answers a country learned from Wi-Fi: with the Wi-Fi
   * source. Other sources are tried after it. */
  bool ok = false;
  /* Measured on an AX201 (firmware 68): only the BIOS source is taken; the
   * Wi-Fi, ME and MCC-API sources answer status 4 and change nothing. An
   * AX200 (cc-a0-68) answered "00" to BIOS and Wi-Fi (issue #1): ME and
   * MCC-API are tried too, each logged with what the firmware answered. */
  for (int source : {int(IWX_MCC_SOURCE_BIOS), int(IWX_MCC_SOURCE_WIFI), int(IWX_MCC_SOURCE_ME),
                     int(IWX_MCC_SOURCE_MCC_API)}) {
    std::string got;
    if (update_mcc(alpha2, source, &got) == 0 && got == alpha2) {
      ok = true;
      break;
    }
  }
  nic_unlock();
  return ok;
}

int IwxDevice::phy_ctxt_cmd(uint32_t action) { return phy_cmd(0, _channel, _width, action); }

int IwxDevice::phy_cmd(unsigned phy_id, uint8_t channel, unsigned width_mhz, uint32_t action) {
  const bool is_2ghz = channel <= 14;
  uint8_t width = (width_mhz >= 80 && !is_2ghz) ? IWX_PHY_VHT_CHANNEL_MODE80
                        : (width_mhz >= 40)            ? IWX_PHY_VHT_CHANNEL_MODE40
                                                    : IWX_PHY_VHT_CHANNEL_MODE20;
  /* The station can use more 80 MHz blocks than the legacy AWDL choices. */
  uint8_t pos = IWX_PHY_VHT_CTRL_POS_1_BELOW;
  if (width == IWX_PHY_VHT_CHANNEL_MODE80) {
    const int primary = iwx_primary80_position(channel);
    if (primary >= 0) pos = static_cast<uint8_t>(primary);
    else width = IWX_PHY_VHT_CHANNEL_MODE20;
  } else if (width == IWX_PHY_VHT_CHANNEL_MODE40) {
    pos = (channel % 8 == 4 || channel == 149 || channel == 157 || channel <= 7)
              ? IWX_PHY_VHT_CTRL_POS_1_BELOW
              : IWX_PHY_VHT_CTRL_POS_1_ABOVE;
  }
  const uint8_t rx_ant = valid_rx_ant();
  const uint8_t chains = (rx_ant & (rx_ant - 1)) ? 2 : 1;
  const uint32_t rxchain = (uint32_t(rx_ant) << IWX_PHY_RX_CHAIN_VALID_POS) |
                           (uint32_t(chains) << IWX_PHY_RX_CHAIN_CNT_POS) |
                           (uint32_t(chains) << IWX_PHY_RX_CHAIN_MIMO_CNT_POS);
  const uint32_t id = IWX_FW_CMD_ID_AND_COLOR(phy_id, 0);
  const uint32_t lmac = (is_2ghz || !_fw.has_capa(IWX_UCODE_TLV_CAPA_CDB_SUPPORT))
                            ? IWX_LMAC_24G_INDEX
                            : IWX_LMAC_5G_INDEX;
  const uint8_t phy_ver = cmd_version(IWX_LONG_GROUP, IWX_PHY_CONTEXT_CMD);
  if (phy_ver == 3 || (bz() && phy_ver != IWX_FW_CMD_VER_UNKNOWN && phy_ver >= 3)) {
    const uint8_t rlc_ver = bz() ? cmd_version(IWX_DATA_PATH_GROUP, IWX_RLC_CONFIG_CMD) : IWX_FW_CMD_VER_UNKNOWN;
    const bool rlc_separate = bz() && rlc_ver != IWX_FW_CMD_VER_UNKNOWN && rlc_ver >= 2;
    iwx_phy_context_cmd cmd{};
    cmd.id_and_color = htole32(id);
    cmd.action = htole32(action);
    cmd.lmac_id = htole32(lmac);
    cmd.ci.band = is_2ghz ? IWX_PHY_BAND_24 : IWX_PHY_BAND_5;
    cmd.ci.channel = htole32(channel);
    cmd.ci.width = width;
    cmd.ci.ctrl_pos = pos;
    cmd.rxchain_info = htole32(rlc_separate ? 0u : rxchain);
    int err = send_cmd(IWX_PHY_CONTEXT_CMD, &cmd, sizeof(cmd), false, nullptr);
    if (!err && bz() && rlc_ver == 2 && action != IWX_FW_CTXT_ACTION_REMOVE) {
      iwx_rlc_config_cmd rlc{};
      rlc.phy_id = htole32(phy_id);
      rlc.rlc.rx_chain_info = htole32(rxchain);
      err = send_cmd(IWX_WIDE_ID(IWX_DATA_PATH_GROUP, IWX_RLC_CONFIG_CMD), &rlc, sizeof(rlc), false, nullptr);
    }
    return err;
  }
  if (_fw.has_capa(IWX_UCODE_TLV_CAPA_ULTRA_HB_CHANNELS)) {
    iwx_phy_context_cmd_uhb cmd{};
    cmd.id_and_color = htole32(id);
    cmd.action = htole32(action);
    cmd.ci.band = is_2ghz ? IWX_PHY_BAND_24 : IWX_PHY_BAND_5;
    cmd.ci.channel = htole32(channel);
    cmd.ci.width = width;
    cmd.ci.ctrl_pos = pos;
    cmd.rxchain_info = htole32(rxchain);
    cmd.txchain_info = htole32(valid_tx_ant());
    return send_cmd(IWX_PHY_CONTEXT_CMD, &cmd, sizeof(cmd), false, nullptr);
  }
  iwx_phy_context_cmd_v1 cmd{};
  cmd.id_and_color = htole32(id);
  cmd.action = htole32(action);
  cmd.ci.band = is_2ghz ? IWX_PHY_BAND_24 : IWX_PHY_BAND_5;
  cmd.ci.channel = channel;
  cmd.ci.width = width;
  cmd.ci.ctrl_pos = pos;
  cmd.rxchain_info = htole32(rxchain);
  cmd.txchain_info = htole32(valid_tx_ant());
  return send_cmd(IWX_PHY_CONTEXT_CMD, &cmd, sizeof(cmd), false, nullptr);
}

/* The AWDL listener: ForbiddenItlwm's monitor-mode MAC context. Its node
 * address is the AWDL address, which is what makes the firmware acknowledge
 * frames sent to us; the filters let everything else through as well. */
int IwxDevice::mac_ctxt_cmd(uint32_t action) {
  static const uint8_t kAwdlBssid[6] = {0x00, 0x25, 0x00, 0xff, 0x94, 0x73};
  static const uint8_t kBroadcast[6] = {0xff, 0xff, 0xff, 0xff, 0xff, 0xff};
  iwx_mac_ctx_cmd cmd{};
  cmd.id_and_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
  cmd.action = htole32(action);
  if (action == IWX_FW_CTXT_ACTION_REMOVE)
    return send_cmd(IWX_MAC_CONTEXT_CMD, &cmd, sizeof(cmd), false, nullptr);
  uint32_t type = IWX_FW_MAC_TYPE_LISTENER;
  if (_opt.mac_type == MacType::Ibss) type = IWX_FW_MAC_TYPE_IBSS;
  if (_opt.mac_type == MacType::Sta) type = IWX_FW_MAC_TYPE_BSS_STA;
  cmd.mac_type = htole32(type);
  cmd.tsf_id = htole32(IWX_TSF_ID_A);
  std::memcpy(cmd.node_addr, _address.data(), 6);
  /* The listener keeps the broadcast BSSID even with experimental A-MPDU
   * sending: 0.1.22 gave it AWDL's BSSID and ACK rates there, and on an AX200
   * discovery stopped (PSF count frozen, 0 frames addressed to us, no peer for
   * minutes) while 0.1.20 with the broadcast BSSID still found the iPhone (#4). */
  /* Experimental A-MPDU only, ONLY once the peer has agreed (_agg_active, set
   * in agg_enable): ForbiddenItlwm's listener in its active BA state
   * (awdlCoexBaFilterOff, filter 3): AWDL's BSSID, ACK rates, group frames
   * only. Never apply this during discovery or while asking for Block Ack:
   * 0.1.28 stripped IN_CONTROL_AND_MGMT / IN_PROMISC during asking and the
   * firmware dropped every ADDBA Response (asks 80, agreed 0, #4). */
  const bool ba_listener =
      _opt.mac_type == MacType::Listener && _opt.aggregate && _agg_active && !_promisc && _ba_station;
  std::memcpy(cmd.bssid_addr, (_opt.mac_type == MacType::Listener && !ba_listener) ? kBroadcast : kAwdlBssid, 6);
  if (_opt.mac_type != MacType::Listener || ba_listener) {
    /* ACK rates: the OFDM basics on 5 GHz, CCK and OFDM on 2.4 GHz. */
    cmd.cck_rates = htole32(_channel <= 14 ? 0x0f : 0);
    cmd.ofdm_rates = htole32(0x15); /* 6, 12, 24 */
    if (_opt.mac_type != MacType::Listener) cmd.qos_flags = htole32(IWX_MAC_QOS_FLG_TGN);
  }
  cmd.filter_flags = htole32(ba_listener ? IWX_MAC_FILTER_ACCEPT_GRP
                                         : (_promisc ? IWX_MAC_FILTER_IN_PROMISC : 0u) |
                                               IWX_MAC_FILTER_IN_CONTROL_AND_MGMT | IWX_MAC_FILTER_ACCEPT_GRP |
                                               IWX_MAC_FILTER_IN_BEACON | IWX_MAC_FILTER_IN_PROBE_REQUEST |
                                               IWX_MAC_FILTER_IN_CRC32);
  if (_opt.mac_type == MacType::Ibss) {
    cmd.ibss.bi = htole32(100);
    cmd.ibss.bi_reciprocal = htole32(iwx_reciprocal(100));
  } else if (_opt.mac_type == MacType::Sta) {
    cmd.sta.is_assoc = htole32(action != IWX_FW_CTXT_ACTION_ADD);
    cmd.sta.bi = htole32(100);
    cmd.sta.bi_reciprocal = htole32(iwx_reciprocal(100));
    cmd.sta.dtim_interval = htole32(100);
    cmd.sta.dtim_reciprocal = htole32(iwx_reciprocal(100));
    cmd.sta.listen_interval = htole32(10);
    cmd.sta.assoc_id = htole32(1);
  }
  return send_cmd(IWX_MAC_CONTEXT_CMD, &cmd, sizeof(cmd), false, nullptr);
}

int IwxDevice::binding_cmd(uint32_t action) {
  /* With the station on the listener's channel, both MACs share binding 0. */
  uint32_t macs[2] = {IWX_FW_CMD_ID_AND_COLOR(0, 0), IWX_FW_CMD_ID_AND_COLOR(1, 0)};
  const unsigned n = (_sta_mac_added && _sta_shared_binding) ? 2 : 1;
  return binding_for(0, 0, macs, n, _channel, action);
}

int IwxDevice::binding_for(unsigned id, unsigned phy, const uint32_t *macs, unsigned nmacs,
                           uint8_t channel, uint32_t action) {
  iwx_binding_cmd cmd{};
  cmd.id_and_color = htole32(IWX_FW_CMD_ID_AND_COLOR(id, 0));
  cmd.action = htole32(action);
  cmd.phy = htole32(IWX_FW_CMD_ID_AND_COLOR(phy, 0));
  for (unsigned i = 0; i < IWX_MAX_MACS_IN_BINDING; i++)
    cmd.macs[i] = htole32(i < nmacs ? macs[i] : IWX_FW_CTXT_INVALID);
  cmd.lmac_id = htole32((channel <= 14 || !_fw.has_capa(IWX_UCODE_TLV_CAPA_CDB_SUPPORT))
                            ? IWX_LMAC_24G_INDEX
                            : IWX_LMAC_5G_INDEX);
  uint32_t status = 0;
  const int err = send_cmd_status(IWX_BINDING_CONTEXT_CMD, &cmd, sizeof(cmd), &status);
  return err ? err : (status ? EIO : 0);
}

int IwxDevice::add_monitor_sta() {
  iwx_add_sta_cmd cmd{};
  cmd.sta_id = IWX_MONITOR_STA_ID;
  cmd.station_type = IWX_STA_GENERAL_PURPOSE;
  cmd.mac_id_n_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
  std::memset(cmd.addr, 0, sizeof(cmd.addr)); /* etheranyaddr */
  cmd.add_modify = 0;
  cmd.station_flags_msk = htole32(IWX_STA_FLG_FAT_EN_MSK | IWX_STA_FLG_MIMO_EN_MSK);
  cmd.tid_disable_tx = htole16(0xffff);
  uint32_t status = IWX_ADD_STA_SUCCESS;
  const int err = send_cmd_status(IWX_ADD_STA, &cmd, sizeof(cmd), &status);
  if (err) return err;
  return (status & IWX_ADD_STA_STATUS_MASK) == IWX_ADD_STA_SUCCESS ? 0 : EIO;
}

/* The firmware picks the queue number (TVQM); iwx_tvqm_enable_txq. */
int IwxDevice::enable_monitor_queue() { return enable_queue(_dataq, IWX_MONITOR_STA_ID, IWX_MGMT_TID); }

int IwxDevice::enable_queue(TxRing &ring, uint8_t sta_id, uint8_t tid) {
  std::vector<uint8_t> resp;
  int err;
  if (use_mld() && cmd_version(IWX_DATA_PATH_GROUP, IWX_SCD_QUEUE_CONFIG_CMD) == 3) {
    /* MLD / API 100: SCD_QUEUE_CONFIG_CMD v3 (0x05:0x17) replaces legacy
     * SCD_QUEUE_CFG; TX_QUEUE_CFG_ENABLE_QUEUE is not valid in v3 flags. */
    iwx_scd_queue_cfg_cmd cmd{};
    cmd.operation = htole32(IWX_SCD_QUEUE_ADD);
    cmd.u.add.sta_mask = htole32(1u << sta_id);
    cmd.u.add.tid = tid;
    cmd.u.add.flags = 0;
    cmd.u.add.cb_size = htole32(IWX_TFD_QUEUE_CB_SIZE(ring.count));
    cmd.u.add.bc_dram_addr = htole64(ring.bc_tbl.pa);
    cmd.u.add.tfdq_dram_addr = htole64(ring.desc.pa);
    err = send_cmd(IWX_WIDE_ID(IWX_DATA_PATH_GROUP, IWX_SCD_QUEUE_CONFIG_CMD), &cmd, sizeof(cmd), true, &resp);
  } else {
    iwx_tx_queue_cfg_cmd cmd{};
    cmd.sta_id = sta_id;
    cmd.tid = tid;
    cmd.flags = htole16(IWX_TX_QUEUE_CFG_ENABLE_QUEUE);
    cmd.cb_size = htole32(IWX_TFD_QUEUE_CB_SIZE(ring.count));
    cmd.byte_cnt_addr = htole64(ring.bc_tbl.pa);
    cmd.tfdq_addr = htole64(ring.desc.pa);
    err = send_cmd(IWX_SCD_QUEUE_CFG, &cmd, sizeof(cmd), true, &resp);
  }
  if (err) return err;
  const auto *pkt = reinterpret_cast<const iwx_rx_packet *>(resp.data());
  if ((pkt->hdr.group_id & IWX_CMD_FAILED_MSK) ||
      iwx_rx_packet_payload_len(pkt) != sizeof(iwx_tx_queue_cfg_rsp))
    return EIO;
  const auto *r = reinterpret_cast<const iwx_tx_queue_cfg_rsp *>(pkt->data);
  ring.qid = le16toh(r->queue_number);
  /* The pointer as the firmware keeps it; the slot is it modulo the ring. */
  ring.cur = le16toh(r->write_pointer) % wrap();
  ring.tail = ring.cur & (ring.count - 1);
  ring.queued = 0;
  _log("transmit queue " + std::to_string(ring.qid) + " assigned for station " +
       std::to_string(sta_id) + ", write pointer " + std::to_string(ring.cur));
  return 0;
}

int IwxDevice::disable_queue(uint8_t sta_id, uint8_t tid) {
  if (!use_mld()) return 0;
  const uint8_t ver = cmd_version(IWX_DATA_PATH_GROUP, IWX_SCD_QUEUE_CONFIG_CMD);
  if (ver == IWX_FW_CMD_VER_UNKNOWN || ver == 0) return 0;
  iwx_scd_queue_cfg_cmd cmd{};
  cmd.operation = htole32(IWX_SCD_QUEUE_REMOVE);
  cmd.u.remove.sta_mask = htole32(1u << sta_id);
  cmd.u.remove.tid = htole32(tid);
  return send_cmd(IWX_WIDE_ID(IWX_DATA_PATH_GROUP, IWX_SCD_QUEUE_CONFIG_CMD), &cmd, sizeof(cmd), false, nullptr);
}

int IwxDevice::mld_mac_cmd(uint32_t action, const uint8_t *address) {
  iwx_mac_config_cmd cmd{};
  cmd.id_and_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
  cmd.action = htole32(action);
  if (action != IWX_FW_CTXT_ACTION_REMOVE) {
    cmd.mac_type = htole32(IWX_FW_MAC_TYPE_LISTENER);
    std::memcpy(cmd.local_mld_addr, address ? address : _address.data(), 6);
    cmd.filter_flags = htole32((_promisc ? IWX_MAC_CFG_FILTER_PROMISC : 0u) |
                               IWX_MAC_CFG_FILTER_ACCEPT_CONTROL_AND_MGMT |
                               IWX_MAC_CFG_FILTER_ACCEPT_GRP |
                               IWX_MAC_CFG_FILTER_ACCEPT_BEACON |
                               IWX_MAC_CFG_FILTER_ACCEPT_PROBE_REQ);
  }
  return send_cmd(IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_MAC_CONFIG_CMD), &cmd, sizeof(cmd), false, nullptr);
}

int IwxDevice::mld_link_add() {
  iwx_link_config_cmd cmd{};
  cmd.action = htole32(IWX_FW_CTXT_ACTION_ADD);
  cmd.link_id = htole32(0);
  cmd.mac_id = htole32(0);
  cmd.phy_id = htole32(IWX_FW_CTXT_INVALID);
  std::memcpy(cmd.local_link_addr, _address.data(), 6);
  cmd.spec_link_id = 0;
  return send_cmd(IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_LINK_CONFIG_CMD), &cmd, sizeof(cmd), false, nullptr);
}

int IwxDevice::mld_link_modify(bool active, uint32_t modify_mask, const uint8_t *address) {
  iwx_link_config_cmd cmd{};
  cmd.action = htole32(IWX_FW_CTXT_ACTION_MODIFY);
  cmd.link_id = htole32(0);
  cmd.mac_id = htole32(0);
  cmd.phy_id = htole32(0);
  std::memcpy(cmd.local_link_addr, address ? address : _address.data(), 6);
  cmd.modify_mask = htole32(modify_mask);
  cmd.active = htole32(active ? 1u : 0u);
  cmd.cck_rates = htole32(_channel <= 14 ? 0x0fu : 0u);
  cmd.ofdm_rates = htole32(0x15u); /* 6, 12, 24 */
  cmd.short_slot = htole32(_channel > 14 ? 1u : 0u);
  return send_cmd(IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_LINK_CONFIG_CMD), &cmd, sizeof(cmd), false, nullptr);
}

int IwxDevice::mld_add_monitor_sta() {
  iwx_sta_cfg_cmd_v2 cmd{};
  cmd.sta_id = htole32(IWX_MONITOR_STA_ID);
  cmd.link_id = htole32(0);
  cmd.station_type = htole32(IWX_STATION_TYPE_BCAST_MGMT);
  if (_fw.has_capa(IWX_UCODE_TLV_CAPA_STA_EXP_MFP_SUPPORT)) cmd.mfp = htole32(1);
  const uint8_t ver = cmd_version(IWX_MAC_CONF_GROUP, IWX_STA_CONFIG_CMD);
  const size_t sz =
      (ver != IWX_FW_CMD_VER_UNKNOWN && ver > 1) ? sizeof(iwx_sta_cfg_cmd_v2) : sizeof(iwx_sta_cfg_cmd_v1);
  return send_cmd(IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_STA_CONFIG_CMD), &cmd, sz, false, nullptr);
}

int IwxDevice::monitor_smart_fifo(uint32_t state) {
  iwx_sf_cfg_cmd sf{};
  sf.state = htole32(state);
  sf.watermark[IWX_SF_LONG_DELAY_ON] = htole32(IWX_SF_W_MARK_SCAN);
  sf.watermark[IWX_SF_FULL_ON] = htole32(state == IWX_SF_FULL_ON ? IWX_SF_W_MARK_LEGACY : IWX_SF_W_MARK_MIMO2);
  for (unsigned i = 0; i < IWX_SF_NUM_SCENARIO; i++)
    for (unsigned j = 0; j < IWX_SF_NUM_TIMEOUT_TYPES; j++)
      sf.long_delay_timeouts[i][j] = htole32(IWX_SF_LONG_DELAY_AGING_TIMER);
  if (state == IWX_SF_FULL_ON) {
    static const uint32_t full_on[IWX_SF_NUM_SCENARIO][IWX_SF_NUM_TIMEOUT_TYPES] = {
        {IWX_SF_SINGLE_UNICAST_AGING_TIMER, IWX_SF_SINGLE_UNICAST_IDLE_TIMER},
        {IWX_SF_AGG_UNICAST_AGING_TIMER, IWX_SF_AGG_UNICAST_IDLE_TIMER},
        {IWX_SF_MCAST_AGING_TIMER, IWX_SF_MCAST_IDLE_TIMER},
        {IWX_SF_BA_AGING_TIMER, IWX_SF_BA_IDLE_TIMER},
        {IWX_SF_TX_RE_AGING_TIMER, IWX_SF_TX_RE_IDLE_TIMER}};
    std::memcpy(sf.full_on_timeouts, full_on, sizeof(full_on));
  } else {
    static const uint32_t defaults[IWX_SF_NUM_SCENARIO][IWX_SF_NUM_TIMEOUT_TYPES] = {
        {IWX_SF_SINGLE_UNICAST_AGING_TIMER_DEF, IWX_SF_SINGLE_UNICAST_IDLE_TIMER_DEF},
        {IWX_SF_AGG_UNICAST_AGING_TIMER_DEF, IWX_SF_AGG_UNICAST_IDLE_TIMER_DEF},
        {IWX_SF_MCAST_AGING_TIMER_DEF, IWX_SF_MCAST_IDLE_TIMER_DEF},
        {IWX_SF_BA_AGING_TIMER_DEF, IWX_SF_BA_IDLE_TIMER_DEF},
        {IWX_SF_TX_RE_AGING_TIMER_DEF, IWX_SF_TX_RE_IDLE_TIMER_DEF}};
    std::memcpy(sf.full_on_timeouts, defaults, sizeof(defaults));
  }
  return send_cmd(IWX_REPLY_SF_CFG_CMD, &sf, sizeof(sf), false, nullptr);
}

bool IwxDevice::start_monitor(uint8_t channel, unsigned width_mhz, const uint8_t address[6]) {
  _channel = channel;
  _width = width_mhz;
  std::memcpy(_address.data(), address, 6);
  if (!nic_lock()) return false;
  auto bz_step_check = [&](const char *step) -> bool {
    if (!bz()) return true;
    const uint32_t c = rd(IWX_CSR_INT);
    const uint32_t hw = rd(IWX_CSR_MSIX_HW_INT_CAUSES_AD);
    const bool bad = (c != 0xffffffffu && (c & (IWX_CSR_INT_BIT_SW_ERR | IWX_CSR_INT_BIT_HW_ERR))) ||
                     (hw != 0xffffffffu && (hw & (IWX_MSIX_HW_INT_CAUSES_REG_SW_ERR_BZ | IWX_MSIX_HW_INT_CAUSES_REG_HW_ERR)));
    if (!bad) return true;
    _log(std::string("Bz error latched after ") + step + ": CSR_INT " + hex(c) + ", MSIX_HW_CAUSES " +
         hex(hw) + ", MSIX_FH_CAUSES " + hex(rd(IWX_CSR_MSIX_FH_INT_CAUSES_AD)));
    return false;
  };
  if (!bz_step_check("init")) {
    nic_unlock();
    check_health();
    return false;
  }
  int err = phy_ctxt_cmd(IWX_FW_CTXT_ACTION_ADD);
  if (err) _log("PHY context add failed (" + std::to_string(err) + ")");
  else _phy_added = true;
  if (!err && !bz_step_check("PHY_CONTEXT_CMD")) err = EIO;
  if (use_mld()) {
    if (!err) {
      err = mld_mac_cmd(IWX_FW_CTXT_ACTION_ADD);
      if (err) _log("MLD MAC config add failed (" + std::to_string(err) + ")");
      else _mac_added = true;
    }
    if (!err && !bz_step_check("MAC_CONFIG_CMD")) err = EIO;
    if (!err && !_fw.has_api(IWX_UCODE_TLV_API_SMART_FIFO_OFFLOAD)) {
      /* iwlwifi's MLD monitor has no associated station: leave Smart FIFO
       * uninitialized before binding. BE200 API 100 owns Smart FIFO itself. */
      err = monitor_smart_fifo(IWX_SF_UNINIT);
      if (err) _log("MLD monitor Smart FIFO config failed (" + std::to_string(err) + ")");
    }
    if (!err) {
      err = mld_link_add();
      if (err) _log("MLD link add failed (" + std::to_string(err) + ")");
      else _link_added = true;
    }
    if (!err && !bz_step_check("LINK_CONFIG_CMD(ADD)")) err = EIO;
    if (!err) {
      /* Bind link 0 to PHY 0 while inactive, then activate with basic rates. */
      err = mld_link_modify(false, 0);
      if (err) _log("MLD link PHY bind failed (" + std::to_string(err) + ")");
    }
    if (!err && !bz_step_check("LINK_CONFIG_CMD(BIND)")) err = EIO;
    if (!err) {
      err = mld_link_modify(true, IWX_LINK_CONTEXT_MODIFY_ACTIVE | IWX_LINK_CONTEXT_MODIFY_RATES_INFO);
      if (err) _log("MLD link activate failed (" + std::to_string(err) + ")");
      else _link_active = true;
    }
    if (!err && !bz_step_check("LINK_CONFIG_CMD(ACTIVATE)")) err = EIO;
    if (!err) {
      err = mld_add_monitor_sta();
      if (err) _log("MLD monitor station add failed (" + std::to_string(err) + ")");
      else _sta_added = true;
    }
    if (!err && !bz_step_check("STA_CONFIG_CMD")) err = EIO;
    if (!err) {
      err = enable_monitor_queue();
      if (err) _log("transmit queue setup failed (" + std::to_string(err) + ")");
      else _queue_enabled = true;
    }
    if (!err && !bz_step_check("SCD_QUEUE_CONFIG_CMD")) err = EIO;
  } else {
    if (!err) {
      err = mac_ctxt_cmd(IWX_FW_CTXT_ACTION_ADD);
      if (err) _log("MAC context add failed (" + std::to_string(err) + ")");
      else _mac_added = true;
    }
    if (!err) {
      err = binding_cmd(IWX_FW_CTXT_ACTION_ADD);
      if (err) _log("binding failed (" + std::to_string(err) + ")");
      else _binding_added = true;
    }
    if (!err) {
      err = add_monitor_sta();
      if (err) _log("monitor station add failed (" + std::to_string(err) + ")");
      else _sta_added = true;
    }
    if (!err) {
      err = enable_monitor_queue();
      if (err) _log("transmit queue setup failed (" + std::to_string(err) + ")");
      else _queue_enabled = true;
    }
    /* The rest of iwx_run for a monitor: the MAC context again, now "running",
     * smart FIFO fully on, every multicast let through, no MAC power save, and
     * the whole air time for this binding where the firmware wants quotas. */
    if (!err) {
      err = mac_ctxt_cmd(IWX_FW_CTXT_ACTION_MODIFY);
      if (err) _log("MAC context modify failed (" + std::to_string(err) + ")");
    }
  }
  if (!err && !use_mld()) {
    err = monitor_smart_fifo(IWX_SF_FULL_ON);
    if (err) _log("smart FIFO config failed (" + std::to_string(err) + ")");
  }
  if (!err && !use_mld()) {
    /* MLD listeners already accept group frames in MAC_CONFIG. On MLD,
     * MCAST_FILTER_CMD is for an associated station with a real BSSID. */
    /* A byte buffer: the struct ends in a zero-size array. */
    alignas(4) uint8_t buf[roundup(sizeof(iwx_mcast_filter_cmd), 4)] = {};
    auto *mc = reinterpret_cast<iwx_mcast_filter_cmd *>(buf);
    mc->filter_own = 1;
    mc->pass_all = 1;
    std::memset(mc->bssid, 0xff, sizeof(mc->bssid));
    err = send_cmd(IWX_MCAST_FILTER_CMD, buf, sizeof(buf), false, nullptr);
    if (err) _log("multicast filter failed (" + std::to_string(err) + ")");
  }
  if (!err && !use_mld()) {
    /* MLD listener MACs have no BSS power context and gl-c0-fm-c0-100 hangs on
     * legacy MAC_PM_POWER_TABLE (0xa9); device-wide POWER_TABLE_CMD already
     * disabled power save during init. */
    iwx_mac_power_cmd pm{};
    pm.id_and_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
    pm.keep_alive_seconds = htole16(25);
    err = send_cmd(IWX_MAC_PM_POWER_TABLE, &pm, sizeof(pm), false, nullptr);
    if (err) _log("MAC power table failed (" + std::to_string(err) + ")");
  }
  if (!err && !use_mld() && !_fw.has_capa(IWX_UCODE_TLV_CAPA_DYNAMIC_QUOTA)) {
    iwx_time_quota_cmd q{};
    for (unsigned i = 0; i < IWX_MAX_BINDINGS; i++)
      q.quotas[i].id_and_color = htole32(IWX_FW_CTXT_INVALID);
    q.quotas[0].id_and_color = htole32(IWX_FW_CMD_ID_AND_COLOR(0, 0));
    q.quotas[0].quota = htole32(IWX_MAX_QUOTA);
    err = send_cmd(IWX_TIME_QUOTA_CMD, &q, sizeof(q), false, nullptr);
    if (err) _log("time quota failed (" + std::to_string(err) + ")");
  }
  nic_unlock();
  if (bz()) {
    /* A firmware assertion may arrive during or right after monitor bring-up.
     * Always dump error tables if a fault latched before returning failure. */
    check_health();
    if (_fw_error) return false;
  }
  if (!err)
    _log("listening on channel " + std::to_string(_channel) + " at " + std::to_string(_width) +
         " MHz");
  return err == 0;
}

bool IwxDevice::set_channel(uint8_t channel, unsigned width_mhz) {
  if (!_phy_added) return false;
  if (channel == _channel && width_mhz == _width) return true;
  const uint8_t old_channel = _channel;
  const unsigned old_width = _width;
  _channel = channel;
  _width = width_mhz;
  /* Changing band under a live binding is what itlwm refuses (it asserts the
   * firmware on CDB parts); a modify within one band is safe. */
  if ((old_channel <= 14) != (channel <= 14)) {
    _log("channel change across bands is not supported live");
    _channel = old_channel;
    _width = old_width;
    return false;
  }
  if (!nic_lock()) return false;
  const int err = phy_ctxt_cmd(IWX_FW_CTXT_ACTION_MODIFY);
  nic_unlock();
  if (err) {
    _log("channel change failed (" + std::to_string(err) + ")");
    _channel = old_channel;
    _width = old_width;
    return false;
  }
  _log("now on channel " + std::to_string(channel));
  return true;
}

bool IwxDevice::set_address(const uint8_t address[6]) {
  if (std::memcmp(address, _address.data(), 6) == 0) return true;
  if (!_mac_added) {
    std::memcpy(_address.data(), address, 6);
    return true;
  }
  if (!nic_lock()) return false;
  int err = 0;
  if (use_mld()) {
    /* awdld picks its own address. Change both firmware contexts with the
     * link inactive, and commit our address only once firmware has accepted it. */
    const bool reactivate = _link_added && _link_active;
    if (reactivate) {
      err = mld_link_modify(false, IWX_LINK_CONTEXT_MODIFY_ACTIVE);
      if (!err) _link_active = false;
    }
    if (!err) err = mld_mac_cmd(IWX_FW_CTXT_ACTION_MODIFY, address);
    if (!err && _link_added) err = mld_link_modify(false, 0, address);
    if (!err && reactivate) {
      err = mld_link_modify(true, IWX_LINK_CONTEXT_MODIFY_ACTIVE | IWX_LINK_CONTEXT_MODIFY_RATES_INFO, address);
      if (!err) _link_active = true;
    }
    if (!err) std::memcpy(_address.data(), address, 6);
  } else {
    std::memcpy(_address.data(), address, 6);
    err = mac_ctxt_cmd(IWX_FW_CTXT_ACTION_MODIFY);
  }
  nic_unlock();
  if (err) _log("address change failed (" + std::to_string(err) + ")");
  return err == 0;
}
