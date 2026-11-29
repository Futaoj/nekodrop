// SPDX-License-Identifier: GPL-2.0-only
#pragma once

#include <cstddef>
#include <cstdint>

/* CPU-only storage used by the device thread at PASSIVE_LEVEL. */
void *plat_alloc_passive(size_t bytes);
void plat_free_passive(void *buffer);

class RadioBytes {
public:
  RadioBytes() = default;
  RadioBytes(const RadioBytes &) = delete;
  RadioBytes &operator=(const RadioBytes &) = delete;
  ~RadioBytes() { clear(); }

  bool allocate(size_t bytes) {
    auto *p = bytes ? static_cast<uint8_t *>(plat_alloc_passive(bytes)) : nullptr;
    if (bytes && !p) return false;
    clear();
    _data = p;
    _size = bytes;
    return true;
  }
  void clear() {
    if (_data) plat_free_passive(_data);
    _data = nullptr;
    _size = 0;
  }
  uint8_t *data() { return _data; }
  const uint8_t *data() const { return _data; }
  size_t size() const { return _size; }

private:
  uint8_t *_data = nullptr;
  size_t _size = 0;
};
