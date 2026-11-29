// SPDX-License-Identifier: GPL-2.0-only
#pragma once
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace wifi {
/* A validated QoS header has its QoS Control immediately after A3/A4.
 * HT Control, if present, follows QoS Control. */
inline size_t qos_offset(const uint8_t *frame) { return (frame[1] & 3u) == 3u ? 30u : 24u; }

inline bool reorderable(const uint8_t *frame, size_t len) {
  if (len < 26 || (frame[0] & 0xfcu) != 0x88u || (frame[1] & 0x04u) || (frame[22] & 15u)) return false;
  return len >= qos_offset(frame) + 2 + ((frame[1] & 0x80u) ? 4u : 0u);
}

inline bool single_tid_bar(const uint8_t *frame, size_t len, const uint8_t local[6]) {
  return len >= 20 && frame[0] == 0x84 && !(frame[16] & 2u) && !(frame[18] & 15u) &&
         std::memcmp(frame + 4, local, 6) == 0;
}
} // namespace wifi
