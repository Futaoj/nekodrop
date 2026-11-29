// SPDX-License-Identifier: GPL-2.0-only
#include "radio_session.h"
#include "cards.h"
#include <windows.h>
#include <cctype>
#include <cstdlib>

namespace intel_radio {
namespace {
bool parse_rate(const std::string &s, TxRate &rate) {
  if (s.size() > 3 && (s[0] == 'M' || s[0] == 'm') && (s[1] == 'C' || s[1] == 'c')) {
    rate.kind = TxRate::Ht;
    rate.mcs = static_cast<unsigned>(std::atoi(s.c_str() + 3));
    return rate.mcs <= 15;
  }
  const double mbps = std::atof(s.c_str());
  if (mbps <= 0) return false; /* "auto", "client": keep the default */
  rate.kind = TxRate::Legacy;
  rate.mbps_x2 = static_cast<unsigned>(mbps * 2 + 0.5);
  return true;
}

std::string exe_dir() {
  char path[MAX_PATH] = {};
  GetModuleFileNameA(nullptr, path, MAX_PATH);
  std::string s = path;
  const size_t slash = s.find_last_of("\\/");
  return slash == std::string::npos ? "." : s.substr(0, slash);
}

} // namespace
bool parse_options(int argc, char **argv, Options &o) {
  o.dev.firmware_dir = exe_dir() + "\\firmware";
  for (int i = 1; i < argc; i++) {
    const std::string a = argv[i];
    const auto value = [&]() -> std::string { return i + 1 < argc ? argv[++i] : ""; };
    if (a == "--width") o.width = static_cast<unsigned>(std::atoi(value().c_str()));
    else if (a == "--country") o.dev.country = value();
    else if (a == "--firmware") o.dev.firmware_dir = value();
    else if (a == "--mac-type") {
      const std::string t = value();
      if (t == "listener") o.dev.mac_type = RadioMacType::Listener;
      else if (t == "ibss") o.dev.mac_type = RadioMacType::Ibss;
      else if (t == "sta") o.dev.mac_type = RadioMacType::Sta;
      else return false;
    } else if (a == "--data-rate") o.fixed_rate = parse_rate(value(), o.data_rate);
    else if (a == "--verbose") o.dev.verbose = true;
    else if (a == "--no-card") o.no_card = true;
    else if (a == "--kernel") o.kernel = true;
    else if (a == "--pcap") o.pcap = value();
    else if (a == "--sta-config") o.sta_config = value();
    else if (a == "--retries" || a == "--capture") value();
    else if (a == "--no-block-ack") o.no_block_ack = true;
    else if (a == "--aggregate") o.aggregate = o.dev.aggregate = true;
    else if (a == "--he80") o.he80 = o.dev.he80 = true;
    else if (a == "--fast-unlock") o.fast_unlock = true;
    else if (a == "--coex-plan") o.coex_plan = true;
    else if (a == "--family") {
      o.dev.family_device = cards::family_device(value());
      if (!o.dev.family_device) return false;
    }
    else if (a == "--tx-window") {
      const int n = std::atoi(value().c_str());
      if (n < 1 || n > 64) return false;
      o.tx_window = static_cast<unsigned>(n);
    }
    else if (a == "--bt-coex") {
      const int n = std::atoi(value().c_str());
      if (n < 1 || n > 3) return false;
      o.dev.bt_coex = static_cast<uint32_t>(n);
    }
    else if (a == "--no-aggregate" || a == "--no-quick-submit") {}
    else if (!a.empty() && std::isdigit(static_cast<unsigned char>(a[0])) && !o.channel)
      o.channel = static_cast<uint8_t>(std::atoi(a.c_str()));
    else return false;
  }
  if (!o.channel) return false;
  if (!o.width) o.width = o.channel <= 14 ? 20 : 80;
  if (o.width != 20 && o.width != 40 && o.width != 80) return false;
  if (o.dev.country.size() != 2) return false;
  for (auto &c : o.dev.country) c = static_cast<char>(std::toupper(static_cast<unsigned char>(c)));
  return true;
}
} // namespace intel_radio
