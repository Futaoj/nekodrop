// SPDX-License-Identifier: GPL-2.0-only
#pragma once
#include <cstddef>
#include <cstdint>
#include <string>

namespace mtk {
std::string hex32(uint32_t value);
size_t ieee80211_hdrlen(uint16_t frame_control);
inline uint16_t read_le16(const uint8_t *p) {
  return static_cast<uint16_t>(p[0] | (static_cast<uint16_t>(p[1]) << 8));
}

} // namespace mtk
