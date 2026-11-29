// SPDX-License-Identifier: GPL-2.0-only
/*
 * 32-bit DMA physical memory pool for MT7921/MT7922 WFDMA.
 *
 * Linux mt7921/pci.c sets DMA_BIT_MASK(32). This pool uses Windows AWE
 * (AllocateUserPhysicalPages) and filters for physical frames below 4 GiB
 * (PFN < 0x100000), sorting them so physically contiguous runs can be carved
 * for WFDMA descriptor rings while single 4 KiB pages back TX/RX buffers.
 */
#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include "../../iwxradio/src/dma.h"

namespace mtk {

struct DmaBuf {
  uint8_t *va = nullptr;
  uint32_t pa = 0; /* 32-bit bus address (< 4 GiB) */
  size_t size = 0;
  explicit operator bool() const { return va != nullptr; }
};

class DmaPool32 {
public:
  static constexpr size_t kPageBytes = DmaPool::kPageBytes;
  bool init(size_t pages, size_t minimum, std::string &error) {
    return _pool.init(pages, minimum, error, 1ull << 32);
  }
  DmaBuf alloc(size_t size, size_t align = 256) { return narrow(_pool.alloc(size, align)); }
  DmaBuf alloc_page() { return narrow(_pool.alloc_page()); }
  void trim() { _pool.trim(); }
  size_t pages_locked() const { return _pool.pages_locked(); }
  size_t pages_used() const { return _pool.pages_used(); }

private:
  static DmaBuf narrow(::DmaBuf b) { return {b.va, static_cast<uint32_t>(b.pa), b.size}; }
  DmaPool _pool;
};

} // namespace mtk
