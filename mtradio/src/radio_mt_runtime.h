// SPDX-License-Identifier: GPL-2.0-only
#pragma once
#include <array>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <optional>
#include <string>

class Mt7902;
namespace mt_radio {
using Clock = std::chrono::steady_clock;
using Mac = std::array<uint8_t, 6>;
extern std::atomic<bool> g_stop, g_card_dead, g_stations_up;
void say(const char *format, ...);
std::string mac_str(const uint8_t *mac);
struct Options {
  uint8_t channel = 0;
  uint8_t width = 0;
  std::string country = "CN";
  std::string fw_dir;
  std::string data_rate = "auto";
  bool aggregate = true;
  unsigned test_rx = 0, test_tx = 0, test_kinds = 0, test_sta = 0, test_switch = 0, run_for = 0;
  bool test_scan = false;
  int only = -1;
  std::string sta_config;
};

std::optional<Options> parse(int argc, char **argv);
bool open_monitor(Mt7902 &dev, const Options &options);
bool has_probe(const Options &options);
int run_probe(Mt7902 &dev, const Options &options);
int run_relay(Mt7902 &dev, const Options &options);
/* ---- 802.11 helpers ---- */
constexpr uint8_t kAwdlBssid[6] = {0x00, 0x25, 0x00, 0xff, 0x94, 0x73};

inline uint16_t fc_of(const uint8_t *f) { return static_cast<uint16_t>(f[0] | f[1] << 8); }
inline bool is_mgmt(uint16_t fc) { return ((fc >> 2) & 3) == 0; }
inline bool is_data(uint16_t fc) { return ((fc >> 2) & 3) == 2; }
inline bool is_action(uint16_t fc) { return (fc & 0xfc) == 0xd0; }
inline bool is_beacon(uint16_t fc) { return (fc & 0xfc) == 0x80; }

/* AWDL action frames: category 127 (vendor), Apple OUI 00:17:f2, type 8. */
inline bool is_awdl(const uint8_t *f, size_t len) {
  return len >= 30 && is_action(fc_of(f)) && f[24] == 127 && f[25] == 0x00 && f[26] == 0x17 &&
         f[27] == 0xf2 && f[28] == 0x08;
}
} // namespace mt_radio
