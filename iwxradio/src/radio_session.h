// SPDX-License-Identifier: GPL-2.0-only
#pragma once
#include "radio_backend.h"

#include <atomic>
#include <deque>
#include <mutex>
#include <string>
#include <vector>

class PipeServer;
namespace intel_radio {
extern std::atomic<bool> g_stop;
bool stopping();
void log_line(const std::string &line);
struct Options {
  uint8_t channel = 0;
  unsigned width = 0; /* 0: 80 on 5 GHz, 20 on 2.4 GHz, as winawdl */
  RadioOpenOptions dev; /* any backend's open() takes these */
  TxRate data_rate{TxRate::Legacy, 48, 0}; /* 24 Mb/s */
  bool fixed_rate = false;  /* --data-rate given: no rate ladder */
  bool no_block_ack = false;
  std::string sta_config; /* --sta-config: join this network beside AWDL */
  /* Test mode: serve the pipe without touching the card, and report what the
   * client sends. Checks the radio link against awdld with no hardware. */
  bool no_card = false;
  /* --kernel: the card runs nekodrop-wlan.sys (Windows keeps its Wi-Fi);
   * AWDL goes through the driver's NekodropAwdl interface. */
  bool kernel = false;
  /* --pcap FILE: every received frame, with radiotap, for Wireshark. */
  std::string pcap;
  /* --tx-window N (experimental "faster sending"): AWDL unicast frames kept in
   * flight, 8 by default; above 8 the doorbell is also rung once per batch. */
  unsigned tx_window = 8;
  /* --aggregate (experimental "A-MPDU sending"): Block Ack and firmware
   * aggregation to the iPhone, with ForbiddenItlwm's peer-schedule pause. */
  bool aggregate = false;
  /* --he80 (experimental "high-throughput mode"): Wi-Fi 6 HE80 TX TLC +
   * 8 KiB RX DMA buffers + ADDBA RX A-MSDU negotiation. */
  bool he80 = false;
  /* --fast-unlock (experimental "fast passive-channel unlock", #11): on a
   * passive 5 GHz AWDL channel, discovery scans at 1.5, 12 and 30 s over the
   * non-DFS channels instead of the one full scan at 10 s, and the country
   * the firmware really holds as the starting point (radio_backend.h). Off:
   * the radio behaves exactly as before. */
  bool fast_unlock = false;
  /* --coex-plan (experimental, ForbiddenItlwm PR #30): with the station on
   * another 5 GHz channel than AWDL, name the router in some of our 16
   * entries, stay silent and hold aggregate sending in them (coex_plan.h). */
  bool coex_plan = false;
};
bool parse_options(int argc, char **argv, Options &options);

constexpr uint16_t kStaEthernet = 0x100; /* inbox: a frame from the TAP adapter */
constexpr uint16_t kScanRequest = 0x101; /* inbox: "scan" on stdin (the service's Wi-Fi list) */
constexpr uint16_t kRejoinRequest = 0x102; /* inbox: "rejoin" on stdin (the service's gateway probe failed) */
struct Request {
  uint16_t type;
  std::vector<uint8_t> payload;
};

class Mailbox {
public:
  void push(Request r) {
    std::lock_guard<std::mutex> l(_m);
    _q.push_back(std::move(r));
  }
  bool pop(Request &r) {
    std::lock_guard<std::mutex> l(_m);
    if (_q.empty()) return false;
    r = std::move(_q.front());
    _q.pop_front();
    return true;
  }
  size_t size() {
    std::lock_guard<std::mutex> l(_m);
    return _q.size();
  }

private:
  std::mutex _m;
  std::deque<Request> _q;
};

struct Session {
  std::atomic<bool> ready{false}, failed{false}, client_connected{false};
  uint8_t bssid_filter[6]{};
  std::atomic<bool> have_filter{false};
  std::mutex filter_mutex;
  void run(Options &opt, PipeServer &pipe, Mailbox &inbox);
};
} // namespace intel_radio
