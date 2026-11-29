// SPDX-License-Identifier: GPL-2.0-only
#include "../src/mt7902.h"
#include "../../radio_common/connac_station.h"
#include <cstdio>
#include <cstring>

struct TestDevice {
  using PeerCaps = Mt7902::PeerCaps;
  using RxFrame = Mt7902::RxFrame;
  static constexpr uint8_t kApWcid = 1, kStationOmac = 1;
  static uint16_t tx_rate_ofdm(unsigned) { return 0; }
  static uint16_t tx_rate_cck(unsigned) { return 0; }
  static uint16_t tx_rate_ht(unsigned) { return 0; }
  bool set_station_identity(const uint8_t *, const uint8_t *) { return true; }
  void clear_station_identity() {}
  bool sta_add(uint8_t, const uint8_t *, const PeerCaps &, uint8_t) { return true; }
  bool sta_remove(uint8_t, const uint8_t *, uint8_t) { return true; }
  bool sta_ba(uint8_t, const uint8_t *, uint8_t, uint16_t, uint16_t, bool, bool, uint8_t) { return true; }
  int transmit_sta(const uint8_t *, size_t, uint8_t, uint8_t) { return 0; }
};
static int connac_transmit_fixed(TestDevice &, const uint8_t *, size_t, uint16_t, bool) { return 0; }
#include "../../radio_common/connac_station.inl"

#define CHECK(v) do { if (!(v)) { std::fprintf(stderr, "line %d: %s\n", __LINE__, #v); return 1; } } while (0)
int main() {
  TestDevice device;
  ConnacStation<TestDevice> station(device, [](const std::string &) {});
  StaParams p{};
  p.ht = true;
  p.addr[0] = p.bssid[0] = 2;
  p.addr[5] = 1;
  p.bssid[5] = 2;
  CHECK(station.sta_join(p) && station.sta_associated(1, 1));
  CHECK(station.sta_add_rx_ba(5, 4095, 64));
  uint8_t f[38] = {0x88, 0x83};
  std::memcpy(f + 4, p.addr, 6);
  std::memcpy(f + 10, p.bssid, 6);
  f[30] = 5;
  f[34] = 1;
  RxFrame rx{};
  station.receive({f, sizeof(f), -40, 6});
  CHECK(!station.take(rx));
  station.receive({f, sizeof(f), -40, 6});
  CHECK(station.stats().rx_repeat == 1);
  f[22] = 0xf0;
  f[23] = 0xff;
  station.receive({f, sizeof(f), -40, 6});
  CHECK(station.take(rx) && rx.data[23] == 0xff);
  CHECK(station.take(rx) && rx.data[23] == 0);
  f[22] = 0x30;
  f[23] = 0;
  station.receive({f, sizeof(f), -40, 6});
  CHECK(!station.take(rx));
  uint8_t bar[20] = {0x84};
  std::memcpy(bar + 4, p.addr, 6);
  bar[17] = 0x50;
  bar[18] = 0x30;
  station.receive({bar, sizeof(bar), -40, 6});
  CHECK(!station.take(rx));
  std::memcpy(bar + 10, p.bssid, 6);
  station.receive({bar, sizeof(bar), -40, 6});
  CHECK(station.take(rx) && rx.data[22] == 0x30);
  CHECK(station.sta_remove_rx_ba(5) && !station.take(rx));
  return 0;
}
