// SPDX-License-Identifier: GPL-2.0-only
#pragma once
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace radio {
struct TxRadiotap {
  size_t length = 0;
  unsigned rate_x2 = 0;
  const uint8_t *mcs = nullptr;
  const uint8_t *vht = nullptr;
  bool no_ack = false;
};

inline bool parse_tx_radiotap(const uint8_t *p, size_t len, TxRadiotap &result) {
  if (!p || len < 8 || p[0] != 0) return false;
  TxRadiotap view;
  view.length = p[2] | (size_t(p[3]) << 8);
  if (view.length < 8 || view.length > len) return false;
  uint32_t present;
  std::memcpy(&present, p + 4, 4);
  // All three daemons produce and consume standard TX fields through VHT.
  // Unknown fields have unknown lengths, so their bounds cannot be checked.
  if (present & 0x7fc00000u) return false;
  size_t pos = 8;
  uint32_t ext = present;
  while (ext & 0x80000000u) {
    if (pos + 4 > view.length) return false;
    std::memcpy(&ext, p + pos, 4);
    if (ext & 0x7fffffffu) return false;
    pos += 4;
  }
  constexpr struct { uint8_t align, size; } fields[] = {
      {8,8}, {1,1}, {1,1}, {2,4}, {2,2}, {1,1}, {1,1}, {2,2}, {2,2}, {2,2}, {1,1},
      {1,1}, {1,1}, {1,1}, {2,2}, {2,2}, {1,1}, {1,1}, {4,8}, {1,3}, {4,8}, {2,12}};
  for (unsigned bit = 0; bit < sizeof(fields) / sizeof(fields[0]); ++bit) {
    if (!(present & (1u << bit))) continue;
    const size_t mask = fields[bit].align - 1u;
    pos = (pos + mask) & ~mask;
    if (pos + fields[bit].size > view.length) return false;
    switch (bit) {
    case 2: view.rate_x2 = p[pos]; break;
    case 15: view.no_ack = (p[pos] & 8u) != 0; break;
    case 19: view.mcs = p + pos; break;
    case 21: view.vht = p + pos; break;
    }
    pos += fields[bit].size;
  }
  result = view;
  return true;
}
} // namespace radio
