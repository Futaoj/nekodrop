// SPDX-License-Identifier: GPL-2.0-only
/* plat.h for the user-mode radio. */
#include "plat.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>

uint64_t now_us() {
  static LARGE_INTEGER freq = [] {
    LARGE_INTEGER f;
    QueryPerformanceFrequency(&f);
    return f;
  }();
  LARGE_INTEGER t;
  QueryPerformanceCounter(&t);
  /* Quotient and remainder: counter * 1000000 overflows after ~21 days of
   * uptime at 10 MHz (Codex review #13). */
  const uint64_t c = static_cast<uint64_t>(t.QuadPart), hz = static_cast<uint64_t>(freq.QuadPart);
  return c / hz * 1000000ull + c % hz * 1000000ull / hz;
}

void delay_us(unsigned us) {
  if (us >= 2000) {
    Sleep(us / 1000);
    return;
  }
  const uint64_t end = now_us() + us;
  while (now_us() < end) YieldProcessor();
}

void plat_fence() { std::atomic_thread_fence(std::memory_order_seq_cst); }

void *plat_alloc_passive(size_t bytes) { return std::malloc(bytes); }
void plat_free_passive(void *buffer) { std::free(buffer); }

bool plat_read_file(const std::string &path, RadioBytes &out, std::string &error) {
  FILE *f = std::fopen(path.c_str(), "rb");
  if (!f) {
    error = "cannot open " + path;
    return false;
  }
  const long size = std::fseek(f, 0, SEEK_END) == 0 ? std::ftell(f) : -1;
  if (size <= 0 || std::fseek(f, 0, SEEK_SET) != 0 || !out.allocate(static_cast<size_t>(size))) {
    std::fclose(f);
    error = "cannot load " + path;
    return false;
  }
  const size_t got = std::fread(out.data(), 1, out.size(), f);
  std::fclose(f);
  if (got != out.size()) {
    out.clear();
    error = "short read from " + path;
    return false;
  }
  return true;
}

#include <cstdarg>
int plat_snprintf(char *buf, size_t size, const char *fmt, ...) {
  va_list ap;
  va_start(ap, fmt);
  const int n = std::vsnprintf(buf, size, fmt, ap);
  va_end(ap);
  return n;
}
