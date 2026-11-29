// SPDX-License-Identifier: GPL-2.0-only
#pragma once

#include <array>
#include <cstring>
#include "radio_backend.h"
#include "radio_bytes.h"

/* Frames received during a synchronous command must outlive their DMA slots.
 * A handler may poll recursively. Keep its front slot occupied until it
 * returns, and let the outer drain deliver any newly queued frames. */
class DeferredRxQueue {
public:
  static constexpr size_t capacity = 1024;
  bool init(size_t frame_bytes) {
    if (!frame_bytes || frame_bytes > SIZE_MAX / capacity || !_storage.allocate(capacity * frame_bytes))
      return false;
    _frame_bytes = frame_bytes;
    _head = _count = 0;
    return true;
  }

  bool push(const RxFrame &frame) {
    if (_count == capacity || !frame.data || !frame.len || frame.len > _frame_bytes) return false;
    const size_t slot = (_head + _count) % capacity;
    auto *bytes = _storage.data() + slot * _frame_bytes;
    std::memcpy(bytes, frame.data, frame.len);
    _frames[slot] = frame;
    _frames[slot].data = bytes;
    ++_count;
    return true;
  }

  template<class Handler> void drain(const Handler &handler) {
    if (_draining) return;
    _draining = true;
    while (_count) {
      handler(_frames[_head]);
      _head = (_head + 1) % capacity;
      --_count;
    }
    _draining = false;
  }

private:
  RadioBytes _storage;
  std::array<RxFrame, capacity> _frames;
  size_t _frame_bytes = 0, _head = 0, _count = 0;
  bool _draining = false;
};
