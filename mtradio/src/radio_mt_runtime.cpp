// SPDX-License-Identifier: GPL-2.0-only
#include "radio_mt_runtime.h"
#include "mt7902.h"
#include <windows.h>
#include "crash_marker.h"
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <filesystem>

namespace mt_radio {
std::atomic<bool> g_stop{false};
/* The firmware asserted or the card stopped completing frames: the daemon
 * exits so NekoDropService starts a fresh radio (Supervisor's watchdog). */
std::atomic<bool> g_card_dead{false};
/* Peer stations exist: a firmware crash now is blamed on them. */
std::atomic<bool> g_stations_up{false};

BOOL WINAPI on_console(DWORD) {
  g_stop = true;
  return TRUE;
}

void say(const char *f, ...) {
  char line[600];
  va_list a;
  va_start(a, f);
  std::vsnprintf(line, sizeof(line), f, a);
  va_end(a);
  std::printf("radio: %s\n", line);
  std::fflush(stdout);
}

std::string mac_str(const uint8_t *m) {
  char s[18];
  std::snprintf(s, sizeof(s), "%02x:%02x:%02x:%02x:%02x:%02x", m[0], m[1], m[2], m[3], m[4], m[5]);
  return s;
}

std::string find_firmware_dir() {
  namespace fs = std::filesystem;
  std::error_code ec;
  /* Beside the program first (an installed nekodrop ships it), then the
   * MediaTek driver's own copy in the driver store. */
  wchar_t self[MAX_PATH];
  GetModuleFileNameW(nullptr, self, MAX_PATH);
  const fs::path local = fs::path(self).parent_path() / "firmware";
  if (fs::exists(local / "WIFI_RAM_CODE_MT7902_1.bin", ec)) return local.string();
  fs::path best;
  fs::file_time_type best_time{};
  for (const auto &e : fs::directory_iterator(R"(C:\Windows\System32\DriverStore\FileRepository)", ec)) {
    if (!e.is_directory(ec) || e.path().filename().string().rfind("mtkwl", 0) != 0) continue;
    const fs::path ram = e.path() / "WIFI_RAM_CODE_MT7902_1.bin";
    if (!fs::exists(ram, ec) || !fs::exists(e.path() / "WIFI_MT7902_patch_mcu_1_1_hdr.bin", ec)) continue;
    const auto t = fs::last_write_time(ram, ec);
    if (best.empty() || t > best_time) {
      best = e.path();
      best_time = t;
    }
  }
  return best.string();
}

std::optional<Options> parse(int argc, char **argv) {
  if (argc < 2) return std::nullopt;
  Options o;
  const int ch = std::atoi(argv[1]);
  if (ch < 1 || ch > 177) return std::nullopt;
  o.channel = static_cast<uint8_t>(ch);
  for (int i = 2; i < argc; i++) {
    const std::string a = argv[i];
    const bool more = i + 1 < argc;
    if (a == "--width" && more) o.width = static_cast<uint8_t>(std::atoi(argv[++i]));
    else if (a == "--country" && more) o.country = argv[++i];
    else if (a == "--fw-dir" && more) o.fw_dir = argv[++i];
    else if (a == "--data-rate" && more) o.data_rate = argv[++i];
    else if (a == "--no-agg") o.aggregate = false;
    else if (a == "--test-rx" && more) o.test_rx = static_cast<unsigned>(std::atoi(argv[++i]));
    else if (a == "--test-tx" && more) o.test_tx = static_cast<unsigned>(std::atoi(argv[++i]));
    else if (a == "--test-kinds" && more) o.test_kinds = static_cast<unsigned>(std::atoi(argv[++i]));
    else if (a == "--only" && more) o.only = std::atoi(argv[++i]);
    else if (a == "--test-sta" && more) o.test_sta = static_cast<unsigned>(std::atoi(argv[++i]));
    else if (a == "--test-switch" && more) o.test_switch = static_cast<unsigned>(std::atoi(argv[++i]));
    else if (a == "--test-scan") o.test_scan = true;
    else if (a == "--run-for" && more) o.run_for = static_cast<unsigned>(std::atoi(argv[++i]));
    else if (a == "--sta-config" && more) o.sta_config = argv[++i];
    else return std::nullopt;
  }
  if (o.width == 0) o.width = o.channel > 14 ? 80 : 20;
  if (o.width != 20 && o.width != 40 && o.width != 80) return std::nullopt;
  if (o.channel <= 14) o.width = 20;
  if (o.country.size() != 2) return std::nullopt;
  return o;
}

bool open_monitor(Mt7902 &dev, const Options &opt) {
  SetConsoleCtrlHandler(on_console, TRUE);
  SetPriorityClass(GetCurrentProcess(), ABOVE_NORMAL_PRIORITY_CLASS);

  dev.set_logger([](const std::string &l) { std::printf("radio: %s\n", l.c_str()); std::fflush(stdout); });
  dev.set_event_handler([](const uint8_t *d, size_t len) {
    /* Unsolicited firmware events (and answers nobody waited for). */
    if (len < sizeof(mt::McuRxd)) return;
    const auto *r = reinterpret_cast<const mt::McuRxd *>(d);
    /* MCU_EVENT_COREDUMP (0xf0): the firmware asserted. It no longer answers
     * commands nor reports sent frames; only a fresh start brings it back. */
    if (r->eid == 0xf0 && !g_card_dead) {
      const std::string text(reinterpret_cast<const char *>(d) + sizeof(mt::McuRxd), len - sizeof(mt::McuRxd));
      if (text.find("ASSERT") != std::string::npos) {
        say("firmware crashed (%.100s): restarting the radio", text.c_str());
        if (g_stations_up) {
          if (record_station_crash()) say("peer stations off for 30 minutes after this crash");
          else say("could not record the station crash in ProgramData");
        }
        g_card_dead = true;
        g_stop = true;
      }
    }
    static unsigned shown = 0;
    if (shown++ < 60) {
      std::string text;
      for (size_t i = sizeof(mt::McuRxd); i < len && text.size() < 160; i++)
        text += (d[i] >= 32 && d[i] < 127) ? static_cast<char>(d[i]) : '.';
      say("fw-event: eid %02x ext %02x seq %u option %02x len %zu %s", r->eid, r->ext_eid, r->seq, r->option, len,
          text.c_str());
    }
  });
  const std::string fw = opt.fw_dir.empty() ? find_firmware_dir() : opt.fw_dir;
  std::string error;
  if (fw.empty()) error = "no MT7902 firmware found (WIFI_RAM_CODE_MT7902_1.bin)";
  else if (!dev.open(fw, error)) {}
  else if (!dev.radio_start(opt.channel, opt.width, opt.country, error)) {}
  if (!error.empty()) {
    say("bring-up failed: %s", error.c_str());
    dev.close();
    return false;
  }
  say("MT7902 firmware %s, MAC %s", dev.firmware_version().c_str(), mac_str(dev.mac_address()).c_str());
  return true;
}
} // namespace mt_radio
