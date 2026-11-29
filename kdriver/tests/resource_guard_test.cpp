// SPDX-License-Identifier: GPL-2.0-only
#define WIN32_NO_STATUS
#include <windows.h>
#undef WIN32_NO_STATUS
#include <ntstatus.h>
#include "../resource_guard.h"
#include <cstdio>
#include <cstdlib>

#define CHECK(condition) do { if (!(condition)) { \
  std::fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, #condition); std::exit(1); \
} } while (0)

int main() {
  HalResourceGuard guard;
  unsigned abandoned = 0, released = 0;
  auto abandon = [&] { ++abandoned; };
  auto release = [&] { ++released; };
  auto fail = [] { RaiseException(static_cast<DWORD>(STATUS_INSUFFICIENT_RESOURCES), 0, 0, nullptr); return true; };
  CHECK(guard.run([] { return 73; }, -1, abandon, release) == 73);
  CHECK(!guard.run(fail, false, abandon, release));
  CHECK(abandoned == 1 && released == 1 && !guard.failed());
  CHECK(!guard.run([&] {
    CHECK(!guard.run(fail, false, abandon, release));
    CHECK(guard.failed() && released == 1);
    bool called = false;
    CHECK(!guard.run([&] { called = true; return true; }, false, abandon, release));
    CHECK(!called);
    RaiseException(static_cast<DWORD>(STATUS_INSUFFICIENT_RESOURCES), 0, 0, nullptr);
    return true;
  }, false, abandon, release));
  CHECK(abandoned == 3 && released == 2 && !guard.failed());
  CHECK(guard.run([] { return 31; }, -1, abandon, release) == 31);
  return 0;
}
