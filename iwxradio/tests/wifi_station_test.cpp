// SPDX-License-Identifier: GPL-2.0-only
#include "../src/wifi_sta.h"
#include "../src/crypto.h"
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>

#define CHECK(v) do { if (!(v)) { std::fprintf(stderr, "line %d: %s\n", __LINE__, #v); std::exit(1); } } while (0)
using Bytes = std::vector<uint8_t>;
static constexpr uint8_t ap[] = {2, 0, 0, 0, 0, 1}, mac[] = {2, 0, 0, 0, 0, 2};
static Bytes ethernet;

/* The test TAP and radio capture what the station delivers; no system handle
 * or wireless interface is opened. */
TapAdapter::~TapAdapter() = default;
bool TapAdapter::open(const std::string &, std::string &) {
  std::memcpy(_mac.data(), ::mac, 6);
  _handle = this;
  return true;
}
bool TapAdapter::set_connected(bool) { return true; }
bool TapAdapter::write(const uint8_t *data, size_t len) { ethernet.assign(data, data + len); return true; }

struct Radio : StaDevice {
  StaParams params{};
  Bytes tx;
  unsigned installed = 0;
  bool sta_join(const StaParams &p) override { params = p; return true; }
  bool sta_associated(uint16_t, uint8_t) override { return true; }
  void sta_join_update(const StaParams &p) override { params = p; }
  bool sta_set_key(bool, unsigned, const uint8_t[16]) override { ++installed; return true; }
  bool sta_set_mfp(bool) override { return true; }
  bool sta_set_igtk(unsigned, const uint8_t[16], uint64_t) override { ++installed; return true; }
  bool sta_rate_control() override { return true; }
  bool sta_tlc() const override { return true; }
  int sta_transmit(const uint8_t *data, size_t n, const TxRate &, bool) override { tx.assign(data, data + n); return 0; }
  bool sta_add_rx_ba(unsigned, uint16_t, uint16_t) override { return true; }
  bool sta_remove_rx_ba(unsigned) override { return true; }
  void sta_leave() override {}
  const StaParams &sta_params() const override { return params; }
};

static Bytes header(uint8_t subtype, size_t n) {
  Bytes frame(n);
  frame[0] = subtype;
  std::memcpy(frame.data() + 4, mac, 6);
  std::memcpy(frame.data() + 10, ap, 6);
  std::memcpy(frame.data() + 16, ap, 6);
  return frame;
}
static void receive(WifiStation &station, const Bytes &bytes, uint16_t status = 0) {
  station.on_frame({bytes.data(), bytes.size(), -40, 6, 0, status, true});
}
static void be16(Bytes &v, size_t at, size_t n) {
  v[at] = static_cast<uint8_t>(n >> 8);
  v[at + 1] = static_cast<uint8_t>(n);
}
static void eapol(WifiStation &station, const Bytes &body) {
  auto data = header(8, 24);
  data[1] = 2;
  data.insert(data.end(), {0xaa, 0xaa, 3, 0, 0, 0, 0x88, 0x8e});
  data.insert(data.end(), body.begin(), body.end());
  receive(station, data);
}

int main() {
  Bytes rsne{1, 0, 0, 15, 172, 4, 1, 0, 0, 15, 172, 4, 1, 0, 0, 15, 172, 2, 0xc0, 0, 3, 0};
  rsne.resize(22 + 3 * 16, 0); /* Three PMKIDs extend the RSNE beyond 64 bytes. */
  rsne.insert(rsne.end(), {0, 15, 172, 6});
  Bytes ies{48, static_cast<uint8_t>(rsne.size())};
  ies.insert(ies.end(), rsne.begin(), rsne.end());
  ies.insert(ies.end(), {221, 22, 0, 15, 172, 1, 1, 0});
  ies.resize(ies.size() + 16, 0x12);
  rsn::KeyData keys;
  CHECK(rsn::parse(ies, keys) && keys.matches(rsne, false) && !keys.matches(rsne, true));
  Bytes changed = rsne;
  changed[65] ^= 1;
  CHECK(!keys.matches(changed, false));
  ies.insert(ies.end(), {221, 28, 0, 15, 172, 9, 4, 0, 0, 0, 0, 0, 0, 0});
  ies.resize(ies.size() + 16, 0x23);
  CHECK(rsn::parse(ies, keys) && keys.matches(rsne, true));
  Bytes incomplete = ies;
  incomplete.pop_back();
  CHECK(!rsn::parse(incomplete, keys));
  if (ies.size() % 8) {
    ies.push_back(221);
    while (ies.size() % 8) ies.push_back(0);
  }

  Radio radio;
  WifiStation sta(radio, [](const std::string &) {});
  StaConfig cfg;
  cfg.ssid = "test";
  cfg.psk_hex.assign(64, '0');
  cfg.channel = 6;
  std::memcpy(cfg.bssid, ap, 6);
  std::string error;
  CHECK(sta.start(cfg, error));
  auto beacon = header(0x80, 36);
  beacon.insert(beacon.end(), {48, static_cast<uint8_t>(rsne.size())});
  beacon.insert(beacon.end(), rsne.begin(), rsne.end());
  receive(sta, beacon);
  sta.tick(1000);
  auto auth = header(0xb0, 30);
  auth[26] = 2;
  receive(sta, auth);
  receive(sta, header(0x10, 30));
  CHECK(sta.state() == WifiStation::State::Handshake);

  Bytes m1(99);
  m1[0] = m1[4] = 2;
  m1[1] = 3;
  be16(m1, 2, 95);
  be16(m1, 5, 0x008a);
  m1[16] = 1;
  std::fill_n(m1.begin() + 17, 32, uint8_t{0x33});
  eapol(sta, m1);
  CHECK(radio.tx.size() >= 32 + 99 && radio.tx[32 + 6] == 0x0a);
  const auto *snonce = radio.tx.data() + 32 + 17;
  const auto *anonce = m1.data() + 17;
  Bytes context(ap, ap + 6);
  context.insert(context.end(), mac, mac + 6);
  const bool lower = std::memcmp(anonce, snonce, 32) < 0;
  const auto *first = lower ? anonce : snonce, *second = lower ? snonce : anonce;
  context.insert(context.end(), first, first + 32);
  context.insert(context.end(), second, second + 32);
  uint8_t pmk[32]{}, ptk[48]{};
  CHECK(crypto::prf_sha1(pmk, 32, "Pairwise key expansion", context.data(), context.size(), ptk, 48));
  Bytes wrapped;
  CHECK(crypto::aes_wrap(ptk + 16, 16, ies.data(), ies.size(), wrapped));
  Bytes m3 = m1;
  m3[16] = 2;
  be16(m3, 5, 0x13ca);
  be16(m3, 2, 95 + wrapped.size());
  be16(m3, 97, wrapped.size());
  m3.insert(m3.end(), wrapped.begin(), wrapped.end());
  uint8_t mic[20];
  CHECK(crypto::hmac_sha1(ptk, 16, m3.data(), m3.size(), mic));
  std::memcpy(m3.data() + 81, mic, 16);
  eapol(sta, m3);
  CHECK(radio.tx.size() == 32 + 99 && radio.tx[32 + 5] == 3 && radio.installed == 0);
  sta.tick(22000);
  CHECK(sta.state() == WifiStation::State::Running && radio.installed == 3);

  auto amsdu = header(0x88, 26 + 8);
  amsdu[1] = 0x42;
  amsdu[24] = 0x80;
  amsdu.insert(amsdu.end(), mac, mac + 6);
  amsdu.insert(amsdu.end(), ap, ap + 6);
  amsdu.insert(amsdu.end(), {0, 9, 0xaa, 0xaa, 3, 0, 0, 0, 8, 0, 0x45});
  receive(sta, amsdu, kStaRxDecDone | kStaRxMicOk);
  CHECK(ethernet.size() == 15 && ethernet.back() == 0x45);
  sta.stop();
  return 0;
}
