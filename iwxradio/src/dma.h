// SPDX-License-Identifier: GPL-2.0-only
/* Memory the card reads and writes by DMA, from a user-mode process.
 *
 * UMDF gives a user-mode driver register access but no DMA. Following
 * winawdl's design, the process locks physical pages with the documented AWE
 * call AllocateUserPhysicalPages (SeLockMemoryPrivilege) and uses their
 * physical addresses as bus addresses; winawdl measured that this works with
 * Kernel DMA Protection on.
 *
 * winawdl asked for 2 MiB large pages, which a long-running PC may have none
 * of. This pool takes ordinary 4 KiB pages instead: a large batch, sorted by
 * physical address and mapped in that order, so physically adjacent frames
 * are adjacent in the view too. A buffer larger than a page is carved from a
 * run of adjacent frames (the largest this driver needs is 32 KiB, 8 pages);
 * page-sized buffers take any page; pages never handed out are returned by
 * trim(). The Intel 22000 family takes 64-bit addresses, so any frame will do. */
#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

#ifndef NEKO_KERNEL
#include "dma_runs.h"
#endif

struct DmaBuf {
  uint8_t *va = nullptr;
  uint64_t pa = 0;
  size_t size = 0;
  explicit operator bool() const { return va != nullptr; }
};

class DmaPool {
public:
  DmaPool() = default;
  ~DmaPool();
  DmaPool(const DmaPool &) = delete;
  DmaPool &operator=(const DmaPool &) = delete;

  static constexpr size_t kPageBytes = 4096;
  static constexpr bool valid_request(size_t bytes, size_t alignment) {
    return bytes && bytes <= SIZE_MAX - (kPageBytes - 1) && alignment && alignment <= kPageBytes &&
           (alignment & (alignment - 1)) == 0;
  }
#ifndef NEKO_KERNEL
  static constexpr size_t low_probe_pages(uint64_t available_bytes, size_t held_pages = 0) {
    constexpr uint64_t cap = 2ull << 30;
    const uint64_t quarter = available_bytes / 4;
    const size_t max_pages = static_cast<size_t>((quarter < cap ? quarter : cap) / kPageBytes);
    return held_pages < max_pages ? max_pages - held_pages : 0;
  }
#endif

  /* Locks up to `pages` 4 KiB pages; fails below `min_pages`. */
  bool init(size_t pages, size_t min_pages, std::string &error);
#ifndef NEKO_KERNEL
  bool init(size_t pages, size_t min_pages, std::string &error, uint64_t address_limit);
#endif
  /* A zeroed, physically contiguous buffer aligned to `align` (at most 4096).
   * Never freed individually: the pool goes as a whole after DMA stops. */
  DmaBuf alloc(size_t size, size_t align = 256);
  /* One zeroed 4 KiB page. */
  DmaBuf alloc_page();
  /* Returns every page not handed out to Windows. */
  void trim();
  /* Locks `pages` more pages and merges them in, for more runs of adjacent
   * frames. Only before the first allocation. */
  bool grow(size_t pages, std::string &error);
  /* Whether buffers of these sizes (in pages) can all be carved from runs of
   * adjacent frames (best fit, largest first). */
  bool fits(std::vector<size_t> runs) const;
#ifndef NEKO_KERNEL
  /* Reserve the tested spans before singles take them. Consumed by alloc(). */
  bool reserve_runs(std::vector<size_t> runs);
#endif
  /* Physical memory Windows has free, in bytes (0 if unknown). */
  static uint64_t available_bytes();
  /* Longest run of adjacent frames, in pages (a diagnostic). */
  size_t longest_run() const;
  /* How many disjoint runs of `n` adjacent frames there are. */
  size_t runs_of(size_t n) const;
  size_t pages_locked() const {
#ifdef NEKO_KERNEL
    return _used_pages;
#else
    return _frames.size();
#endif
  }
  size_t pages_used() const { return _used_pages; }

private:
  DmaBuf page_at(size_t index);

  uint8_t *_view = nullptr;
  std::vector<uintptr_t> _frames; /* sorted; index i is mapped at _view + i * 4 KiB */
  std::vector<bool> _taken;
#ifndef NEKO_KERNEL
  DmaRuns _runs;
  uint64_t _address_limit = 0;
  DmaRuns::Reservations _reserved;
#endif
  size_t _part = SIZE_MAX;       /* page being packed with small buffers */
  size_t _part_used = 0;
  size_t _used_pages = 0;
};

bool enable_lock_memory_privilege();
