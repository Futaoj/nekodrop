// SPDX-License-Identifier: GPL-2.0-only
#include "../src/deferred_rx.h"
#include <cstdio>
#include <cstdlib>

static bool fail_allocation;
static unsigned live_blocks;
void *plat_alloc_passive(size_t bytes) {
  void *p = fail_allocation ? nullptr : std::malloc(bytes);
  if (p) ++live_blocks;
  return p;
}
void plat_free_passive(void *buffer) {
  std::free(buffer);
  --live_blocks;
}
#define CHECK(condition) do { if (!(condition)) { \
  std::fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, #condition); std::exit(1); \
} } while (0)

int main() {
  {
    RadioBytes bytes;
    fail_allocation = true;
    CHECK(!bytes.allocate(32) && bytes.size() == 0);
    fail_allocation = false;
    CHECK(bytes.allocate(32));
    bytes.data()[0] = 5;
    fail_allocation = true;
    CHECK(!bytes.allocate(64) && bytes.size() == 32 && bytes.data()[0] == 5);
    CHECK(bytes.allocate(0) && live_blocks == 0);
    DeferredRxQueue q;
    CHECK(!q.init(1));
    fail_allocation = false;
    CHECK(!q.init(SIZE_MAX));
    CHECK(q.init(1));
    uint8_t source = 0;
    RxFrame frame{&source, 2, -30, 6, 0, 1, true};
    CHECK(!q.push(frame));
    frame.len = 1;
    fail_allocation = true; /* Receive and delivery need no allocator. */
    for (size_t i = 0; i < q.capacity; ++i) {
      source = static_cast<uint8_t>(i);
      frame.rate_n_flags = static_cast<uint32_t>(i);
      CHECK(q.push(frame));
    }
    CHECK(!q.push(frame));
    size_t seen = 0;
    q.drain([&](const RxFrame &rx) {
      CHECK(rx.rate_n_flags == seen && rx.data[0] == static_cast<uint8_t>(seen));
      if (seen == 1) {
        source = 0;
        frame.rate_n_flags = static_cast<uint32_t>(q.capacity);
        CHECK(q.push(frame));
        unsigned nested = 0;
        q.drain([&](const RxFrame &) { ++nested; });
        CHECK(nested == 0);
        CHECK(rx.data[0] == 1);
      }
      ++seen;
    });
    CHECK(seen == q.capacity + 1);
  }
  CHECK(live_blocks == 0);
  return 0;
}
