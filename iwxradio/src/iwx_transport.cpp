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

/* ---------------------------------------------------------------- commands */

bool IwxDevice::wait_for(const std::function<bool()> &done, unsigned timeout_ms) {
  const uint64_t end = now_us() + uint64_t(timeout_ms) * 1000;
  while (!done()) {
    if (_fw_error || _proxy.failed() || now_us() >= end) return done();
    if (poll() == 0) delay_us(100);
  }
  return true;
}

/* iwx_send_cmd, synchronous only. Returns 0, or an errno-style code. */
/* A name for the commands a log is most likely to show (#16: which one hung). */
static std::string cmd_name(uint32_t id) {
  switch (id & 0xffff) {
  case IWX_PHY_CONTEXT_CMD: return " (PHY_CONTEXT)";
  case IWX_ADD_STA: return " (ADD_STA)";
  case IWX_REMOVE_STA: return " (REMOVE_STA)";
  case IWX_SCD_QUEUE_CFG: return " (SCD_QUEUE_CFG)";
  case IWX_MAC_CONTEXT_CMD: return " (MAC_CONTEXT)";
  case IWX_BINDING_CONTEXT_CMD: return " (BINDING_CONTEXT)";
  case IWX_TIME_QUOTA_CMD: return " (TIME_QUOTA)";
  case IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_SESSION_PROTECTION_CMD): return " (SESSION_PROTECTION)";
  case IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_MAC_CONFIG_CMD): return " (MAC_CONFIG)";
  case IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_LINK_CONFIG_CMD): return " (LINK_CONFIG)";
  case IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_STA_CONFIG_CMD): return " (STA_CONFIG)";
  case IWX_WIDE_ID(IWX_MAC_CONF_GROUP, IWX_STA_REMOVE_CMD): return " (STA_REMOVE)";
  case IWX_WIDE_ID(IWX_DATA_PATH_GROUP, IWX_RX_BAID_ALLOCATION_CONFIG_CMD): return " (RX_BAID_CFG)";
  case IWX_WIDE_ID(IWX_DATA_PATH_GROUP, IWX_SCD_QUEUE_CONFIG_CMD): return " (SCD_QUEUE_CONFIG)";
  case IWX_WIDE_ID(IWX_DATA_PATH_GROUP, IWX_SEC_KEY_CMD): return " (SEC_KEY)";
  default: return "";
  }
}

int IwxDevice::send_cmd(uint32_t id, const void *data, size_t len, bool want_resp,
                        std::vector<uint8_t> *resp, unsigned timeout_ms) {
  if (_fw_error || _proxy.failed()) return ENXIO;
  TxRing &ring = _cmdq;
  const unsigned idx = ring.cur & (ring.count - 1);
  CmdSlot &slot = _cmd_slots[idx];
  if (slot.pending || ring.queued >= ring.count - 1) return ENOSPC;
  if (len > IWX_MAX_CMD_PAYLOAD_SIZE) return EINVAL;

  uint32_t code = id;
  slot.narrow = iwx_cmd_groupid(code) == 0;
  if (slot.narrow) code = IWX_WIDE_ID(IWX_LONG_GROUP, code);

  /* Every command in its own page (no adjacent pages needed for the ring). */
  auto *cmd = reinterpret_cast<iwx_device_cmd *>(_cmd_big[idx].va);
  const uint64_t paddr = _cmd_big[idx].pa;
  const size_t hdrlen = sizeof(cmd->hdr_wide);
  cmd->hdr_wide.cmd = iwx_cmd_opcode(code);
  cmd->hdr_wide.group_id = iwx_cmd_groupid(code);
  cmd->hdr_wide.qid = static_cast<uint8_t>(ring.qid);
  cmd->hdr_wide.idx = static_cast<uint8_t>(idx);
  cmd->hdr_wide.length = htole16(static_cast<uint16_t>(len));
  cmd->hdr_wide.reserved = 0;
  cmd->hdr_wide.version = iwx_cmd_version(code);
  if (len) std::memcpy(cmd->data_wide, data, len);

  auto *desc = reinterpret_cast<iwx_tfh_tfd *>(ring.desc.va) + idx;
  std::memset(desc, 0, sizeof(*desc));
  const size_t total = hdrlen + len;
  desc->tbs[0].tb_len = htole16(static_cast<uint16_t>(std::min<size_t>(total, IWX_FIRST_TB_SIZE)));
  uint64_t a = htole64(paddr);
  std::memcpy(&desc->tbs[0].addr, &a, sizeof(a));
  if (total > IWX_FIRST_TB_SIZE) {
    desc->tbs[1].tb_len = htole16(static_cast<uint16_t>(total - IWX_FIRST_TB_SIZE));
    a = htole64(paddr + IWX_FIRST_TB_SIZE);
    std::memcpy(&desc->tbs[1].addr, &a, sizeof(a));
    desc->num_tbs = htole16(2);
  } else {
    desc->num_tbs = htole16(1);
  }
  slot.pending = true;
  slot.want_resp = want_resp;
  slot.resp.clear();
  ring.queued++;
  ring.cur = (ring.cur + 1) % wrap(); /* the pointer wraps at 256 (65536 on AX210), not at the ring */
  plat_fence();
  wr(IWX_HBUS_TARG_WRPTR, (ring.qid << 16) | ring.cur);

  _cmd_depth++;
  const bool answered = wait_for([&] { return !slot.pending; }, timeout_ms);
  _cmd_depth--;
  if (!answered) {
    _log("firmware command " + hex(id) + cmd_name(id) + " timed out");
    slot.pending = false;
    return _fw_error ? EIO : ETIMEDOUT;
  }
  if (want_resp) {
    if (slot.resp.empty()) return EIO; /* failed, or the response was too long */
    if (resp) *resp = std::move(slot.resp);
  }
  return 0;
}

int IwxDevice::send_cmd_status(uint32_t id, const void *data, size_t len, uint32_t *status) {
  std::vector<uint8_t> resp;
  const int err = send_cmd(id, data, len, true, &resp);
  if (err) return err;
  const auto *pkt = reinterpret_cast<const iwx_rx_packet *>(resp.data());
  if (resp.size() < sizeof(*pkt) + sizeof(iwx_cmd_response) ||
      (pkt->hdr.group_id & IWX_CMD_FAILED_MSK) ||
      iwx_rx_packet_payload_len(pkt) != sizeof(iwx_cmd_response))
    return EIO;
  *status = le32toh(reinterpret_cast<const iwx_cmd_response *>(pkt->data)->status);
  return 0;
}
