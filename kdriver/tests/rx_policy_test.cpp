// SPDX-License-Identifier: GPL-2.0-only
#include "../rx_policy.h"
#include <cstdio>

#define CHECK(condition) do { if (!(condition)) { std::fprintf(stderr, "line %d: %s\n", __LINE__, #condition); return 1; } } while (false)

int main() {
  const unsigned char station[6] = {2, 1, 2, 3, 4, 5}, ap[6] = {2, 5, 4, 3, 2, 1};
  unsigned char frame[64] = {0x08, 0x02};
  memcpy(frame + 4, station, 6);
  memcpy(frame + 10, ap, 6);
  const unsigned char eapol[] = {0xaa, 0xaa, 3, 0, 0, 0, 0x88, 0x8e};
  const unsigned char *payload = nullptr;
  size_t size = 0;
  auto accepts = [&](size_t length, bool rsn, bool keyed, unsigned short status = 0, bool stripped = false) {
    return neko_rx::data_payload(frame, length, station, ap, rsn, keyed, status, stripped, payload, size);
  };
  memcpy(frame + 24, eapol, 8);
  CHECK(!accepts(23, true, false));
  CHECK(!accepts(31, true, false));
  CHECK(accepts(32, true, false));
  CHECK(!accepts(32, true, true));
  frame[24 + 6] = 0x08;
  CHECK(!accepts(32, true, false));
  CHECK(accepts(32, false, false));
  frame[4] = 8;
  CHECK(!accepts(32, false, false));
  frame[4] = 1;
  CHECK(accepts(32, false, false));
  frame[10] = 8;
  CHECK(!accepts(32, false, false));
  frame[10] = ap[0];
  frame[0] = 0x88;
  frame[1] = 0xc2;
  CHECK(neko_rx::data_header_length(frame) == 30);
  memcpy(frame + 38, eapol, 8);
  CHECK(!accepts(46, true, true, 6, true));
  CHECK(!accepts(46, true, true, 1u << 11, true));
  CHECK(!accepts(46, true, true, 1u << 6, true));
  constexpr unsigned short good = (1u << 11) | (1u << 6);
  CHECK(accepts(46, true, true, good, true) && payload == frame + 38 && size == 8);
  CHECK(!accepts(53, true, true, good, false));
  CHECK(accepts(54, true, true, good, false) && size == 8);
  frame[1] = 0xc3;
  CHECK(neko_rx::data_header_length(frame) == 36);
  CHECK(!accepts(54, true, true, good));
  frame[0] = 0xc8;
  frame[1] = 2;
  CHECK(!accepts(54, false, false));

  unsigned char body[18] = {1, 0};
  body[8] = 7;
  unsigned short reason = 0;
  CHECK(!neko_rx::disconnect_reason(body, 1, false, false, 0, false, reason));
  CHECK(neko_rx::disconnect_reason(body, 2, false, false, 0, false, reason) && reason == 1);
  CHECK(!neko_rx::disconnect_reason(body, 2, false, true, 0, false, reason));
  CHECK(!neko_rx::disconnect_reason(body, 18, true, true, 6, false, reason));
  CHECK(!neko_rx::disconnect_reason(body, 17, true, true, good, false, reason));
  CHECK(neko_rx::disconnect_reason(body, 18, true, true, good, false, reason) && reason == 7);
  CHECK(neko_rx::disconnect_reason(body, 10, true, true, good, true, reason) && reason == 7);
  return 0;
}
