// SPDX-License-Identifier: GPL-2.0-only
#include "radio_mt_runtime.h"
#include "mt7902.h"
#include <windows.h>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <map>
#include <set>
#include <vector>

namespace mt_radio {
namespace {
/* ---- Self tests on the air ---- */

int test_rx(Mt7902 &dev, unsigned seconds) {
  uint64_t total = 0, beacons = 0, awdl = 0, data = 0, mgmt = 0, ctrl = 0;
  std::map<std::string, std::pair<int, std::string>> aps; /* bssid -> (dbm, ssid) */
  std::set<std::string> awdl_peers;
  std::map<uint8_t, uint64_t> channels;
  dev.set_rx_handler([&](const Mt7902::RxFrame &f) {
    total++;
    channels[f.channel]++;
    const uint16_t fc = fc_of(f.data);
    if (is_data(fc)) data++;
    else if (is_mgmt(fc)) mgmt++;
    else ctrl++;
    if (f.len >= 38 && is_beacon(fc)) {
      beacons++;
      std::string ssid;
      if (f.data[36] == 0 && f.data[37] <= 32 && 38u + f.data[37] <= f.len)
        ssid.assign(reinterpret_cast<const char *>(f.data + 38), f.data[37]);
      aps[mac_str(f.data + 16)] = {f.dbm, ssid};
    }
    if (is_awdl(f.data, f.len)) {
      awdl++;
      awdl_peers.insert(mac_str(f.data + 10));
    }
  });
  const auto end = Clock::now() + std::chrono::seconds(seconds);
  while (Clock::now() < end && !g_stop) {
    if (!dev.poll()) Sleep(1);
  }
  say("test-rx: %llu frames in %u s on channel %u: %llu mgmt (%llu beacons, %llu AWDL), %llu data, %llu control",
      total, seconds, dev.channel(), mgmt, beacons, awdl, data, ctrl);
  for (const auto &c : channels) say("test-rx: %llu frames reported on channel %u", c.second, c.first);
  int shown = 0;
  for (const auto &ap : aps) {
    if (shown++ >= 12) break;
    say("test-rx: AP %s %d dBm \"%s\"", ap.first.c_str(), ap.second.first, ap.second.second.c_str());
  }
  for (const auto &p : awdl_peers) say("test-rx: AWDL peer %s", p.c_str());
  return total ? 0 : 3;
}

/* Unicast probe requests to an access point heard on the channel: it
 * acknowledges each one it hears, so the TX reports say whether the frames
 * left the antenna at all. */
int test_tx(Mt7902 &dev, unsigned seconds) {
  std::optional<Mac> ap;
  int best = -128;
  dev.set_rx_handler([&](const Mt7902::RxFrame &f) {
    if (f.len >= 24 && is_beacon(fc_of(f.data)) && f.dbm > best) {
      best = f.dbm;
      Mac m;
      std::memcpy(m.data(), f.data + 16, 6);
      ap = m;
    }
  });
  const auto listen_end = Clock::now() + std::chrono::seconds(3);
  while (Clock::now() < listen_end && !g_stop)
    if (!dev.poll()) Sleep(1);
  if (!ap) {
    say("test-tx: no access point heard on channel %u", dev.channel());
    return 4;
  }
  say("test-tx: probing %s (%d dBm)", mac_str(ap->data()).c_str(), best);
  uint64_t sent = 0, acked = 0, failed = 0;
  dev.set_tx_status_handler([&](unsigned, bool ok, unsigned) { ok ? acked++ : failed++; });
  const uint8_t *me = dev.mac_address();
  /* The access point's probe responses come to our address: if the card
   * acknowledges them, almost none is a retry. */
  uint64_t responses = 0, retried = 0;
  dev.set_rx_handler([&](const Mt7902::RxFrame &f) {
    if (f.len >= 24 && (fc_of(f.data) & 0xfc) == 0x50 && std::memcmp(f.data + 4, me, 6) == 0) {
      responses++;
      retried += (f.data[1] & 0x08) != 0;
    }
  });
  const auto end = Clock::now() + std::chrono::seconds(seconds);
  uint16_t seq = 0;
  auto next = Clock::now();
  while (Clock::now() < end && !g_stop) {
    if (Clock::now() >= next) {
      uint8_t f[24 + 2 + 8] = {0x40, 0x00};
      std::memcpy(f + 4, ap->data(), 6);
      std::memcpy(f + 10, me, 6);
      std::memcpy(f + 16, ap->data(), 6);
      seq = static_cast<uint16_t>((seq + 1) & 0xfff);
      f[22] = static_cast<uint8_t>(seq << 4);
      f[23] = static_cast<uint8_t>(seq >> 4);
      f[24] = 0; f[25] = 0;                     /* wildcard SSID */
      const uint8_t rates[] = {1, 6, 0x8c, 0x12, 0x98, 0x24, 0xb0, 0x48}; /* 6,9,12,18,24,36 */
      std::memcpy(f + 26, rates, sizeof(rates));
      if (dev.transmit(f, sizeof(f), Mt7902::tx_rate_ofdm(6)) >= 0) sent++;
      next = Clock::now() + std::chrono::milliseconds(20);
    }
    if (!dev.poll()) Sleep(1);
  }
  const auto drain = Clock::now() + std::chrono::milliseconds(500);
  while (Clock::now() < drain) if (!dev.poll()) Sleep(1);
  say("test-tx: %llu probe requests sent, %llu acknowledged, %llu not", sent, acked, failed);
  say("test-tx: %llu probe responses to us, %llu of them retries (%llu%%)", responses, retried,
      responses ? retried * 100 / responses : 0ull);
  say("test-tx: %s", dev.tx_ring_state().c_str());
  std::string types;
  for (unsigned t = 0; t < 32; t++)
    if (dev.rx_types[t]) types += " type" + std::to_string(t) + "=" + std::to_string(dev.rx_types[t]);
  say("test-tx: RX packets by type:%s", types.c_str());
  return acked ? 0 : 5;
}

/* Which kinds of frame the card completes: group action frames (as awdld
 * sends AWDL), with and without NO_ACK, and unicast data on the AC and ALTX
 * queues, to an access point heard here. */
int test_kinds(Mt7902 &dev, unsigned per_kind, int only) {
  std::optional<Mac> ap;
  int best = -128;
  dev.set_rx_handler([&](const Mt7902::RxFrame &f) {
    if (f.len >= 24 && is_beacon(fc_of(f.data)) && f.dbm > best) {
      best = f.dbm;
      Mac m;
      std::memcpy(m.data(), f.data + 16, 6);
      ap = m;
    }
  });
  const auto listen_end = Clock::now() + std::chrono::seconds(3);
  while (Clock::now() < listen_end && !g_stop)
    if (!dev.poll()) Sleep(1);
  if (!ap) {
    say("test-kinds: no access point heard");
    return 4;
  }
  dev.set_rx_handler(nullptr);
  struct Kind { const char *name; bool group; bool data; int no_ack; int altx; uint64_t sent = 0, ok = 0, bad = 0; };
  Kind kinds[] = {{"group action, NO_ACK", true, false, 1, 1},
                  {"group action, no NO_ACK", true, false, 0, 1},
                  {"unicast data, AC queue", false, true, 0, 0},
                  {"unicast data, ALTX queue", false, true, 0, 1},
                  {"unicast action, ALTX", false, false, 0, 1}};
  std::map<unsigned, int> owner;
  dev.set_tx_status_handler([&](unsigned token, bool ok, unsigned) {
    auto it = owner.find(token);
    if (it == owner.end()) return;
    ok ? kinds[it->second].ok++ : kinds[it->second].bad++;
    owner.erase(it);
  });
  const uint8_t *me = dev.mac_address();
  uint16_t seq = 0;
  for (int k = 0; k < 5; k++) {
    if (only >= 0 && k != only) continue;
    Kind &K = kinds[k];
    dev.force_no_ack = K.no_ack;
    dev.force_altx = K.altx;
    for (unsigned i = 0; i < per_kind && !g_stop; i++) {
      uint8_t f[24 + 8 + 16] = {};
      f[0] = K.data ? 0x08 : 0xd0;
      if (K.data) f[1] = 0x01; /* to DS */
      if (K.group) std::memcpy(f + 4, kAwdlBssid, 6), f[4] = 0x01; else std::memcpy(f + 4, ap->data(), 6);
      std::memcpy(f + 10, me, 6);
      std::memcpy(f + 16, ap->data(), 6);
      seq = static_cast<uint16_t>((seq + 1) & 0xfff);
      f[22] = static_cast<uint8_t>(seq << 4);
      f[23] = static_cast<uint8_t>(seq >> 4);
      if (K.data) { const uint8_t llc[8] = {0xaa, 0xaa, 0x03, 0, 0, 0, 0x88, 0x8e}; std::memcpy(f + 24, llc, 8); }
      else { f[24] = 127; f[25] = 0x00; f[26] = 0x17; f[27] = 0xf2; f[28] = 0x08; }
      const int t = dev.transmit(f, sizeof(f), Mt7902::tx_rate_ofdm(6));
      if (t >= 0) { owner[static_cast<unsigned>(t)] = k; K.sent++; }
      const auto gap = Clock::now() + std::chrono::milliseconds(15);
      while (Clock::now() < gap) if (!dev.poll()) Sleep(1);
    }
    const auto drain = Clock::now() + std::chrono::milliseconds(800);
    while (Clock::now() < drain) if (!dev.poll()) Sleep(1);
    say("test-kinds: %-26s sent %llu, completed ok %llu, failed %llu, never reported %llu", K.name, K.sent, K.ok,
        K.bad, K.sent - K.ok - K.bad);
  }
  dev.force_no_ack = dev.force_altx = -1;
  say("test-kinds: %s", dev.tx_ring_state().c_str());
  return 0;
}

/* The station path against an access point heard here: a STA record for
 * it, QoS data through it at the firmware's rate, and the Block Ack
 * commands accepted (the AP never agreed to one, so they are undone). */
int test_sta(Mt7902 &dev, unsigned frames) {
  std::optional<Mac> ap;
  int best = -128;
  dev.set_rx_handler([&](const Mt7902::RxFrame &f) {
    if (f.len >= 24 && is_beacon(fc_of(f.data)) && f.dbm > best) {
      best = f.dbm;
      Mac m;
      std::memcpy(m.data(), f.data + 16, 6);
      ap = m;
    }
  });
  const auto listen_end = Clock::now() + std::chrono::seconds(3);
  while (Clock::now() < listen_end && !g_stop)
    if (!dev.poll()) Sleep(1);
  dev.set_rx_handler(nullptr);
  if (!ap) {
    say("test-sta: no access point heard");
    return 4;
  }
  Mt7902::PeerCaps caps;
  const bool added = dev.sta_add(1, ap->data(), caps);
  say("test-sta: STA record for %s (%d dBm): %s", mac_str(ap->data()).c_str(), best, added ? "accepted" : "refused");
  if (!added) return 6;
  uint64_t sent = 0, ok = 0, bad = 0;
  dev.set_tx_status_handler([&](unsigned, bool acked, unsigned) { acked ? ok++ : bad++; });
  const uint8_t *me = dev.mac_address();
  for (unsigned i = 0; i < frames && !g_stop; i++) {
    uint8_t f[26 + 8 + 1200] = {};
    f[0] = 0x88; /* QoS data */
    f[1] = 0x01; /* to DS */
    std::memcpy(f + 4, ap->data(), 6);
    std::memcpy(f + 10, me, 6);
    std::memcpy(f + 16, ap->data(), 6);
    const uint16_t seq = static_cast<uint16_t>(i + 1);
    f[22] = static_cast<uint8_t>(seq << 4);
    f[23] = static_cast<uint8_t>(seq >> 4);
    const uint8_t llc[8] = {0xaa, 0xaa, 0x03, 0, 0, 0, 0x88, 0x8e};
    std::memcpy(f + 26, llc, 8);
    if (dev.transmit_sta(f, sizeof(f), 1) >= 0) sent++;
    const auto gap = Clock::now() + std::chrono::milliseconds(10);
    while (Clock::now() < gap) if (!dev.poll()) Sleep(1);
  }
  const auto drain = Clock::now() + std::chrono::milliseconds(800);
  while (Clock::now() < drain) if (!dev.poll()) Sleep(1);
  say("test-sta: %llu QoS data frames at the firmware's rate, %llu acknowledged, %llu not, %llu unreported", sent, ok,
      bad, sent - ok - bad);
  const bool rx_ba = dev.sta_ba(1, ap->data(), 0, 1, 64, false, true) && dev.sta_ba(1, ap->data(), 0, 0, 0, false, false);
  const bool tx_ba = dev.sta_ba(1, ap->data(), 0, static_cast<uint16_t>(frames + 1), 64, true, true) && dev.sta_ba(1, ap->data(), 0, 0, 0, true, false);
  say("test-sta: Block Ack commands: receive %s, send %s", rx_ba ? "accepted" : "refused", tx_ba ? "accepted" : "refused");
  say("test-sta: station removed: %s", dev.sta_remove(1, ap->data()) ? "yes" : "no");
  return ok ? 0 : 7;
}

/* How long a channel move takes, between the given channel and the other
 * 5 GHz block (the station/AWDL time sharing pays it twice an entry). */
int test_switch(Mt7902 &dev, unsigned moves) {
  const uint8_t a = dev.channel(), b = a == 100 ? 44 : 100;
  const uint8_t wa = dev.width_mhz();
  /* Frames heard after each move, and on which channel the card says. */
  uint64_t heard = 0, heard_there = 0;
  uint8_t target = 0;
  dev.set_rx_handler([&](const Mt7902::RxFrame &f) {
    heard++;
    heard_there += f.channel == target;
  });
  struct Way {
    const char *name;
    bool sniffer, wait;
  };
  const Way ways[] = {{"switch + sniffer, waiting", true, true},
                      {"switch only, waiting", false, true},
                      {"switch + sniffer, not waiting", true, false},
                      {"switch only, not waiting", false, false}};
  for (const Way &w : ways) {
    dev.move_sniffer = w.sniffer;
    dev.move_wait = w.wait;
    std::vector<uint64_t> total;
    uint64_t steps[3] = {}, failed = 0;
    heard = heard_there = 0;
    for (unsigned i = 0; i < moves && !g_stop; i++) {
      target = i % 2 ? a : b;
      const auto t0 = Clock::now();
      if (!dev.set_channel(target, target > 14 ? wa : 20)) failed++;
      total.push_back(static_cast<uint64_t>(
          std::chrono::duration_cast<std::chrono::microseconds>(Clock::now() - t0).count()));
      for (int k = 0; k < 3; k++) steps[k] += dev.last_move_us[k];
      const auto listen = Clock::now() + std::chrono::milliseconds(120);
      while (Clock::now() < listen)
        if (!dev.poll()) Sleep(1);
    }
    std::sort(total.begin(), total.end());
    const size_t n = total.size();
    say("test-switch: %-30s %zu moves %u<->%u: median %llu us, 90%% %llu us, longest %llu us (RF %llu, sniffer %llu, "
        "timing %llu us average); %llu frames heard after the moves, %llu%% on the channel moved to; %llu failed",
        w.name, n, a, b, n ? total[n / 2] : 0ull, n ? total[n * 9 / 10] : 0ull, n ? total[n - 1] : 0ull,
        n ? steps[0] / n : 0ull, n ? steps[1] / n : 0ull, n ? steps[2] / n : 0ull, heard,
        heard ? heard_there * 100 / heard : 0ull, failed);
  }
  dev.move_sniffer = dev.move_wait = true;
  return 0;
}

/* What the card hears while it visits channels as a Wi-Fi scan does: as
 * brought up, then with AWDL's identity set (as awdld does), each with and
 * without a probe request after every move. */
int test_scan(Mt7902 &dev) {
  const uint8_t home = dev.channel(), home_w = dev.width_mhz();
  const uint8_t chans[] = {36, 44, 100, 108, 149, 157, 1, 6};
  uint64_t frames = 0, beacons = 0, wrong = 0;
  uint8_t target = 0;
  dev.set_rx_handler([&](const Mt7902::RxFrame &f) {
    frames++;
    beacons += f.len >= 36 && ((fc_of(f.data) & 0xfc) == 0x80 || (fc_of(f.data) & 0xfc) == 0x50);
    wrong += f.channel != target;
  });
  const auto visit = [&](const char *name, bool probe) {
    frames = beacons = wrong = 0;
    std::string per;
    for (uint8_t ch : chans) {
      const uint64_t before = frames;
      target = ch;
      dev.set_channel(ch, 20);
      if (probe) {
        uint8_t f[24 + 2 + 10] = {0x40};
        std::memset(f + 4, 0xff, 6);
        std::memcpy(f + 10, dev.mac_address(), 6);
        std::memset(f + 16, 0xff, 6);
        f[24] = 0;
        f[25] = 0;
        const uint8_t rates[] = {1, 8, 0x8c, 0x12, 0x98, 0x24, 0xb0, 0x48, 0x60, 0x6c};
        std::memcpy(f + 26, rates, sizeof(rates));
        dev.force_no_ack = 1;
        dev.transmit(f, sizeof(f), Mt7902::tx_rate_ofdm(6));
        dev.force_no_ack = -1;
      }
      const auto end = Clock::now() + std::chrono::milliseconds(150);
      while (Clock::now() < end)
        if (!dev.poll()) Sleep(1);
      per += " " + std::to_string(ch) + ":" + std::to_string(frames - before);
    }
    dev.set_channel(home, home_w);
    say("test-scan: %-34s %llu frames, %llu beacons, %llu on another channel (per channel:%s)", name, frames, beacons,
        wrong, per.c_str());
  };
  visit("as brought up, listening only", false);
  visit("as brought up, probing", true);
  uint8_t own[6] = {0x42, 0x9a, 0xa1, 0x2c, 0x2f, 0xc5};
  say("test-scan: AWDL identity set: %s", dev.set_identity(own, kAwdlBssid) ? "yes" : "no");
  visit("with AWDL's identity, listening only", false);
  visit("with AWDL's identity, probing", true);
  dev.move_wait = false;
  visit("identity, probing, not waiting", true);
  dev.move_wait = true;
  return 0;
}

} // namespace

bool has_probe(const Options &opt) {
  return opt.test_rx || opt.test_tx || opt.test_kinds || opt.test_sta || opt.test_switch || opt.test_scan;
}

int run_probe(Mt7902 &dev, const Options &opt) {
  if (opt.test_rx) return test_rx(dev, opt.test_rx);
  if (opt.test_tx) return test_tx(dev, opt.test_tx);
  if (opt.test_kinds) return test_kinds(dev, opt.test_kinds, opt.only);
  if (opt.test_sta) return test_sta(dev, opt.test_sta);
  if (opt.test_switch) return test_switch(dev, opt.test_switch);
  if (opt.test_scan) return test_scan(dev);
  return 2;
}
} // namespace mt_radio
