// SPDX-License-Identifier: GPL-2.0-only
#include "radio_shm.h"
#include "dma.h"
#include "tx_radiotap.h"

#include <cstdio>
#include <string>

#define CHECK(x) do { if (!(x)) { std::fprintf(stderr, "line %d: %s\n", __LINE__, #x); return 1; } } while (false)

struct RadioShmTestPeer {
  static RadioShmLayout *layout(RadioShmServer &owner) { return owner._layout; }
};

// Use byte-by-byte wrapping as an independent model of the two-span ring copies.
static int exercise_ring(RadioShmServer &server, RadioShmLayout &layout) {
  uint32_t seed = 0x94e2096bu;
  const auto next = [&] {
    seed ^= seed << 13;
    seed ^= seed >> 17;
    seed ^= seed << 5;
    return seed;
  };
  std::vector<uint8_t> payload(RADIO_LINK_MAX_PAYLOAD), output;
  for (auto &byte : payload) byte = static_cast<uint8_t>(next());
  for (unsigned i = 0; i < 4096; ++i) {
    // Bias towards the physical wrap boundary and the rollover of the 32-bit counters.
    const uint32_t pos = (i % 3 == 0) ? UINT32_MAX - next() % 32 :
                         (i % 3 == 1) ? RADIO_SHM_RING_SIZE - next() % 32 : next();
    const uint32_t lengths[] = {0, 1, 3, 4, RADIO_LINK_MAX_PAYLOAD, RADIO_LINK_MAX_PAYLOAD + 1,
                                UINT32_MAX, 1 + next() % 1024};
    const uint32_t length = lengths[next() % std::size(lengths)];
    const uint64_t record = (uint64_t(length) + 7) & ~uint64_t{3};
    const uint32_t counts[] = {0, 1 + next() % 3, static_cast<uint32_t>(record - 1),
                               static_cast<uint32_t>(record), RADIO_SHM_RING_SIZE,
                               RADIO_SHM_RING_SIZE + 1 + next() % 1024, UINT32_MAX, next()};
    const uint32_t count = counts[next() % std::size(counts)];
    const bool valid_length = length && length <= payload.size();
    auto &tx = layout.tx;
    tx.read_pos = static_cast<LONG>(pos);
    tx.write_pos = static_cast<LONG>(pos + count);
    for (unsigned n = 0; n < 4; ++n)
      tx.data[(pos + n) & RADIO_SHM_RING_MASK] = static_cast<uint8_t>(length >> (8 * n));
    if (valid_length)
      for (uint32_t n = 0; n < length; ++n) tx.data[(pos + 4 + n) & RADIO_SHM_RING_MASK] = payload[n];
    output.assign(1, 0x35);
    const bool readable = valid_length && count <= RADIO_SHM_RING_SIZE && record <= count;
    CHECK(server.pop_tx(output) == readable);
    CHECK(static_cast<uint32_t>(tx.read_pos) == pos + (readable ? static_cast<uint32_t>(record) : count));
    if (readable) CHECK(output.size() == length && std::equal(output.begin(), output.end(), payload.begin()));
    else CHECK(output.size() == 1 && output.front() == 0x35);

    auto &rx = layout.rx;
    rx.write_pos = static_cast<LONG>(pos);
    rx.read_pos = static_cast<LONG>(pos - count);
    const bool writable = valid_length && uint64_t(count) + record <= RADIO_SHM_RING_SIZE;
    CHECK(server.push_rx(payload.data(), length) == writable);
    CHECK(static_cast<uint32_t>(rx.write_pos) == pos + (writable ? static_cast<uint32_t>(record) : 0u));
    if (writable) {
      for (unsigned n = 0; n < 4; ++n)
        CHECK(rx.data[(pos + n) & RADIO_SHM_RING_MASK] == static_cast<uint8_t>(length >> (8 * n)));
      for (uint32_t n = 0; n < length; ++n) CHECK(rx.data[(pos + 4 + n) & RADIO_SHM_RING_MASK] == payload[n]);
    }
  }
  return 0;
}

static int dma_boundaries() {
  constexpr size_t page = DmaPool::kPageBytes;
  constexpr uint64_t gib = 1ull << 30;
  CHECK(DmaPool::low_probe_pages(0) == 0);
  CHECK(DmaPool::low_probe_pages(4 * page - 1) == 0);
  CHECK(DmaPool::low_probe_pages(4 * page) == 1);
  CHECK(DmaPool::low_probe_pages(8 * gib - 1) == 2 * gib / page - 1);
  CHECK(DmaPool::low_probe_pages(8 * gib) == 2 * gib / page);
  CHECK(DmaPool::low_probe_pages(UINT64_MAX) == 2 * gib / page);
  CHECK(DmaPool::low_probe_pages(8 * gib, 2 * gib / page - 2) == 2);
  CHECK(DmaPool::low_probe_pages(4 * page, 7) == 0);
  CHECK(!DmaPool::valid_request(0, 1) && !DmaPool::valid_request(1, 0));
  CHECK(DmaPool::valid_request(1, 1) && DmaPool::valid_request(4 * page, page));
  CHECK(!DmaPool::valid_request(1, 3) && !DmaPool::valid_request(1, page * 2));
  CHECK(DmaPool::valid_request(SIZE_MAX - page + 1, 1) && !DmaPool::valid_request(SIZE_MAX - page + 2, 1));
  return 0;
}

int main() {
  CHECK(dma_boundaries() == 0);
  radio::TxRadiotap rt;
  uint8_t header[32] = {0, 0, 8, 0};
  CHECK(radio::parse_tx_radiotap(header, 8, rt) && rt.length == 8);
  header[0] = 1;
  CHECK(!radio::parse_tx_radiotap(header, 8, rt));
  header[0] = 0;
  header[7] = 0x80;
  CHECK(!radio::parse_tx_radiotap(header, 12, rt));
  header[2] = 12;
  CHECK(radio::parse_tx_radiotap(header, 12, rt));
  header[4] = 4;
  CHECK(!radio::parse_tx_radiotap(header, 13, rt));
  header[2] = 13;
  header[12] = 48;
  CHECK(radio::parse_tx_radiotap(header, 13, rt) && rt.rate_x2 == 48);
  CHECK(!radio::parse_tx_radiotap(header, 12, rt));

  const std::string map = "Local\\neko-shm-test-" + std::to_string(GetCurrentProcessId());
  const std::string rx = map + "-rx", tx = map + "-tx";
  const RadioShmServer::Names names{map.c_str(), rx.c_str(), tx.c_str()};
  for (const auto *collision : {rx.c_str(), tx.c_str()}) {
    HANDLE occupied = CreateEventA(nullptr, FALSE, FALSE, collision);
    CHECK(occupied);
    RadioShmServer server(names, names);
    CHECK(!server.active());
    CloseHandle(occupied);
  }
  RadioShmServer owner(names, names);
  CHECK(owner.active());
  auto *view = RadioShmTestPeer::layout(owner);
  CHECK(view);
  view->epoch = 123;
  RadioShmServer second(names, names);
  CHECK(!second.active() && view->epoch == 123);
  const uint32_t len = 3;
  auto &ring = view->tx;
  // The length ends at the ring boundary and the positions wrap through zero.
  std::memcpy(ring.data + RADIO_SHM_RING_SIZE - 4, &len, 4);
  std::memcpy(ring.data, "abc", 3);
  ring.read_pos = -4;
  ring.write_pos = 4;
  std::vector<uint8_t> out;
  CHECK(owner.pop_tx(out) && out.size() == 3 && !std::memcmp(out.data(), "abc", 3));
  for (uint32_t count : {1u, 2u, 3u, 4u, RADIO_SHM_RING_SIZE + 1, UINT32_MAX}) {
    ring.read_pos = 0;
    ring.write_pos = static_cast<LONG>(count);
    CHECK(!owner.pop_tx(out) && ring.read_pos == ring.write_pos);
  }
  CHECK(exercise_ring(owner, *view) == 0);
  view->rx.write_pos = -1;
  view->rx.read_pos = 0;
  CHECK(!owner.push_rx(header, sizeof(header)));
  return 0;
}
