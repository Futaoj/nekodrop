// SPDX-License-Identifier: GPL-2.0-only
#include "../src/rx_ba_reorder.h"
#include <cstdio>

#define CHECK(v) do { if (!(v)) { std::fprintf(stderr, "line %d: %s\n", __LINE__, #v); return 1; } } while (0)
int main() {
  mtk::RxBaReorder q;
  const uint8_t local[6] = {2, 0, 0, 0, 0, 1};
  const uint8_t peer[6] = {2, 0, 0, 0, 0, 2};
  uint8_t frame[40] = {0x88, 0x83}; /* four addresses and +HTC */
  frame[30] = 3;
  frame[34] = 5;
  std::memcpy(frame + 4, local, 6);
  std::memcpy(frame + 10, peer, 6);
  std::vector<unsigned> emitted;
  auto emit = [&](const uint8_t *data, size_t, uint8_t, int8_t) {
    emitted.push_back((data[22] | (data[23] << 8)) >> 4);
  };
  q.on_addba(peer, 3, 4095, 64, 0, emit);
  CHECK(!q.process(frame, 31, 6, -40, 1, emit));
  frame[0] = 0xc8;
  CHECK(!q.process(frame, sizeof(frame), 6, -40, 1, emit));
  frame[0] = 0x88;
  frame[1] |= 4;
  CHECK(!q.process(frame, sizeof(frame), 6, -40, 1, emit));
  frame[1] &= 0xfb;
  frame[22] = 1;
  CHECK(!q.process(frame, sizeof(frame), 6, -40, 1, emit));
  frame[22] = 0;
  CHECK(q.process(frame, sizeof(frame), 6, -40, 2, emit) && emitted.empty());
  CHECK(q.process(frame, sizeof(frame), 6, -40, 3, emit) && q.duplicates() == 1);
  uint8_t bar[20] = {0x84};
  std::memcpy(bar + 10, peer, 6);
  bar[17] = 0x30;
  q.on_bar(bar, sizeof(bar), local, 4, emit);
  CHECK(emitted.empty());
  std::memcpy(bar + 4, local, 6);
  q.on_bar(bar, sizeof(bar), local, 5, emit);
  CHECK(emitted == std::vector<unsigned>{0});
  frame[22] = 0x20;
  CHECK(q.process(frame, sizeof(frame), 6, -40, 6, emit));
  q.flush_expired(6 + q.kStallTimeoutUs, emit);
  CHECK(emitted.size() == 2 && emitted.back() == 2);
  q.on_delba(peer, 3, emit);
  CHECK(!q.process(frame, sizeof(frame), 6, -40, 8, emit));
  return 0;
}
