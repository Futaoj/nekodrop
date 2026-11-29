// SPDX-License-Identifier: GPL-2.0-only
/* RegProxy (proxy.h) in the kernel: the BAR is mapped by the driver, so every
 * access is a direct MMIO read or write. Close ops run when the hardware is
 * released (NekoHwRelease) to stop DMA, as the UMDF proxy did on handle close. */
#include "plat.h"
#include "proxy.h"
#include "../driver/common/mmio_bounds.h"

/* The Intel reset sequence contains two writes. Keep the operations in the
 * image so replay during teardown never depends on a pool allocation. */
static RegOp g_close_ops[16];
static size_t g_close_count;

RegProxy::~RegProxy() {}

bool RegProxy::open(std::string &error, const std::wstring &) {
  if (!g_neko_card.bar) {
    error = "BAR0 is not mapped";
    return false;
  }
  _handle = const_cast<UCHAR *>(g_neko_card.bar);
  _vendor = g_neko_card.vendor;
  _device = g_neko_card.device;
  _subsystem = g_neko_card.subsystem;
  _bar_len = g_neko_card.bar_len;
  return true;
}

static inline volatile ULONG *reg(void *base, uint32_t off) {
  return reinterpret_cast<volatile ULONG *>(static_cast<UCHAR *>(base) + off);
}

uint32_t RegProxy::read32(uint32_t off) {
  if (!_handle || !neko_mmio_fits(_bar_len, off, 4)) { _failed = true; return 0xffffffffu; }
  return READ_REGISTER_ULONG(reg(_handle, off));
}

void RegProxy::write32(uint32_t off, uint32_t value) {
  if (!_handle || !neko_mmio_fits(_bar_len, off, 4)) { _failed = true; return; }
  WRITE_REGISTER_ULONG(reg(_handle, off), value);
}

void RegProxy::write8(uint32_t off, uint8_t value) {
  if (!_handle || !neko_mmio_fits(_bar_len, off, 1)) { _failed = true; return; }
  WRITE_REGISTER_UCHAR(static_cast<UCHAR *>(_handle) + off, value);
}

void RegProxy::set_bits(uint32_t off, uint32_t bits) { write32(off, read32(off) | bits); }
void RegProxy::clear_bits(uint32_t off, uint32_t bits) { write32(off, read32(off) & ~bits); }

bool RegProxy::batch(std::vector<RegOp> &ops) {
  for (auto &op : ops) {
    switch (op.kind) {
    case 0: op.value = read32(op.offset); break;
    case 1: write32(op.offset, op.value); break;
    case 2: set_bits(op.offset, op.value); break;
    case 3: clear_bits(op.offset, op.value); break;
    default: return false;
    }
  }
  return !_failed;
}

bool RegProxy::set_close_ops(const std::vector<RegOp> &ops) {
  if (ops.size() > RTL_NUMBER_OF(g_close_ops)) return false;
  for (const auto &op : ops)
    if (op.kind < 1 || op.kind > 3 || !neko_mmio_fits(_bar_len, op.offset, 4)) return false;
  for (size_t i = 0; i < ops.size(); ++i) g_close_ops[i] = ops[i];
  g_close_count = ops.size();
  return true;
}

/* The hardware owner calls this while the BAR is mapped, before releasing
 * the DMA buffers. ReleaseHardware/unload can also discard stale state. */
void neko_run_close_ops() {
  if (g_neko_card.bar && g_close_count) {
    for (size_t i = 0; i < g_close_count; ++i) {
      const auto &op = g_close_ops[i];
      if (!neko_mmio_fits(g_neko_card.bar_len, op.offset, 4)) continue;
      volatile ULONG *address = reg(const_cast<UCHAR *>(g_neko_card.bar), op.offset);
      const ULONG value = op.kind == 1 ? op.value : op.kind == 2 ? READ_REGISTER_ULONG(address) | op.value
                                                               : READ_REGISTER_ULONG(address) & ~op.value;
      WRITE_REGISTER_ULONG(address, value);
      (void)READ_REGISTER_ULONG(address); /* Flush the posted PCI write. */
    }
    delay_us(1000);
  }
  g_close_count = 0;
}
