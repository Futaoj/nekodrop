// SPDX-License-Identifier: GPL-2.0-only
#pragma once

#include <cstdint>
#include <cstring>
#include <vector>

namespace rsn {
/* Views into authenticated, unwrapped EAPOL Key Data. Commit these only
 * after the entire IE list and all negotiated key requirements pass. */
struct KeyData {
  const uint8_t *gtk = nullptr, *igtk = nullptr, *rsne = nullptr;
  uint8_t gtk_id = 0, igtk_id = 0, rsne_len = 0;
  uint64_t ipn = 0;

  bool matches(const std::vector<uint8_t> &advertised, bool pmf) const {
    return gtk && (!pmf || igtk) && rsne && !advertised.empty() && advertised.size() == rsne_len &&
           std::memcmp(rsne, advertised.data(), rsne_len) == 0;
  }
};

inline bool parse(const std::vector<uint8_t> &data, KeyData &out) {
  KeyData result;
  for (size_t pos = 0; pos < data.size();) {
    const size_t left = data.size() - pos;
    const uint8_t id = data[pos++];
    if (id == 0xdd && (left == 1 || data[pos] == 0)) {
      while (pos < data.size()) if (data[pos++] != 0) return false;
      break;
    }
    if (left < 2) return false;
    const uint8_t len = data[pos++];
    if (len > left - 2) return false;
    const auto *v = data.data() + pos;
    if (id == 48) {
      if (result.rsne || !len) return false;
      result.rsne = v;
      result.rsne_len = len;
    } else if (id == 0xdd && len >= 4 && v[0] == 0 && v[1] == 0x0f && v[2] == 0xac) {
      if (v[3] == 1) {
        if (result.gtk || len != 22) return false;
        result.gtk_id = v[4] & 3;
        result.gtk = v + 6;
      } else if (v[3] == 9) {
        if (result.igtk || len != 28 || v[5] || (v[4] != 4 && v[4] != 5)) return false;
        result.igtk_id = v[4];
        for (int i = 5; i >= 0; --i) result.ipn = (result.ipn << 8) | v[6 + i];
        result.igtk = v + 12;
      }
    }
    pos += len;
  }
  out = result;
  return true;
}
} // namespace rsn
