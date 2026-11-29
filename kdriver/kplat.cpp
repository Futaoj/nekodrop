// SPDX-License-Identifier: GPL-2.0-only
/*
 * plat.h in the kernel, plus what the C++ library needs there.
 *
 * The hardware layer is shared with the user-mode radio and uses the MSVC
 * standard library (vector, string, deque, function). In the kernel it is
 * built without C++ exceptions. The HAL catches allocation failures at its
 * PASSIVE_LEVEL entry points. Each allocation is also tracked outside the
 * STL so abandoning an interrupted operation releases its temporaries.
 */
#include "plat.h"

#include <ntstrsafe.h>
#include <stdarg.h>
#include <vector>

NekoCard g_neko_card;
static UNICODE_STRING g_firmware_dir; /* without the trailing backslash */

uint64_t now_us() {
  LARGE_INTEGER freq;
  const LARGE_INTEGER t = KeQueryPerformanceCounter(&freq);
  return static_cast<uint64_t>(t.QuadPart) / static_cast<uint64_t>(freq.QuadPart) * 1000000ull +
         (static_cast<uint64_t>(t.QuadPart) % static_cast<uint64_t>(freq.QuadPart)) * 1000000ull /
             static_cast<uint64_t>(freq.QuadPart);
}

void delay_us(unsigned us) {
  if (us >= 1000 && KeGetCurrentIrql() == PASSIVE_LEVEL) {
    LARGE_INTEGER interval;
    interval.QuadPart = -static_cast<LONGLONG>(us) * 10; /* relative, 100 ns units */
    KeDelayExecutionThread(KernelMode, FALSE, &interval);
    return;
  }
  while (us) {
    const unsigned step = us > 50 ? 50 : us; /* KeStallExecutionProcessor: keep it short */
    KeStallExecutionProcessor(step);
    us -= step;
  }
}

void plat_fence() { KeMemoryBarrier(); }

namespace {
struct alignas(MEMORY_ALLOCATION_ALIGNMENT) PoolBlock { LIST_ENTRY link; };
static_assert(sizeof(PoolBlock) % MEMORY_ALLOCATION_ALIGNMENT == 0);
LIST_ENTRY hal_blocks{&hal_blocks, &hal_blocks};

void *allocate_block(size_t bytes, POOL_FLAGS flags, bool tracked) {
  if (bytes > SIZE_MAX - sizeof(PoolBlock)) return nullptr;
  auto *b = static_cast<PoolBlock *>(ExAllocatePool2(flags, sizeof(PoolBlock) + bytes, 'okeN'));
  if (!b) return nullptr;
  /* Only the serialized hardware owner allocates tracked blocks. WiFiCx TLV
   * operations on other threads use the untracked, nullable overload below. */
  if (tracked) InsertTailList(&hal_blocks, &b->link);
  else b->link.Flink = nullptr;
  return b + 1;
}
void free_block(void *p) {
  if (!p) return;
  auto *b = static_cast<PoolBlock *>(p) - 1;
  if (b->link.Flink) RemoveEntryList(&b->link);
  ExFreePoolWithTag(b, 'okeN');
}
} // namespace

void neko_discard_hal_allocations() {
  while (!IsListEmpty(&hal_blocks)) {
    auto *b = CONTAINING_RECORD(RemoveHeadList(&hal_blocks), PoolBlock, link);
    ExFreePoolWithTag(b, 'okeN');
  }
}

void *plat_alloc_passive(size_t bytes) {
  PAGED_CODE();
  return allocate_block(bytes, POOL_FLAG_PAGED, true);
}
void plat_free_passive(void *buffer) { free_block(buffer); }

bool plat_read_file(const std::string &path, RadioBytes &out, std::string &error) {
  PAGED_CODE();
  /* `path` is a firmware file name; the files live in NEKO_FIRMWARE_DIR. */
  const size_t slash = path.find_last_of("/\\");
  const std::string fname = slash == std::string::npos ? path : path.substr(slash + 1);
  std::string full = NEKO_FIRMWARE_DIR "\\";
  full += fname;
  std::vector<WCHAR> wide;
  if (g_firmware_dir.Length) {
    /* The driver store folder the .sys was installed to (INF: DIRID 13). */
    wide.assign(g_firmware_dir.Buffer, g_firmware_dir.Buffer + g_firmware_dir.Length / sizeof(WCHAR));
    wide.push_back(L'\\');
    wide.insert(wide.end(), fname.begin(), fname.end());
    full = "(driver folder)\\" + fname;
  } else {
    wide.assign(full.begin(), full.end());
  }
  wide.push_back(0);
  UNICODE_STRING name;
  RtlInitUnicodeString(&name, wide.data());
  OBJECT_ATTRIBUTES oa;
  InitializeObjectAttributes(&oa, &name, OBJ_KERNEL_HANDLE | OBJ_CASE_INSENSITIVE, nullptr, nullptr);
  HANDLE file;
  IO_STATUS_BLOCK io;
  NTSTATUS st = ZwCreateFile(&file, GENERIC_READ | SYNCHRONIZE, &oa, &io, nullptr, FILE_ATTRIBUTE_NORMAL,
                             FILE_SHARE_READ, FILE_OPEN, FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE,
                             nullptr, 0);
  if (!NT_SUCCESS(st)) {
    error = "cannot open " + full;
    return false;
  }
  FILE_STANDARD_INFORMATION info;
  st = ZwQueryInformationFile(file, &io, &info, sizeof(info), FileStandardInformation);
  if (NT_SUCCESS(st) && info.EndOfFile.QuadPart > 0 && info.EndOfFile.QuadPart < 16 * 1024 * 1024) {
    if (!out.allocate(static_cast<size_t>(info.EndOfFile.QuadPart))) {
      ZwClose(file);
      error = "out of memory";  /* Fits in the string's inline buffer. */
      return false;
    }
    LARGE_INTEGER offset{};
    st = ZwReadFile(file, nullptr, nullptr, nullptr, &io, out.data(), static_cast<ULONG>(out.size()), &offset,
                    nullptr);
    if (NT_SUCCESS(st) && io.Information != out.size()) st = STATUS_END_OF_FILE;
  } else if (NT_SUCCESS(st)) {
    st = STATUS_FILE_INVALID;
  }
  ZwClose(file);
  if (!NT_SUCCESS(st)) {
    out.clear();
    error = "cannot read " + full;
    return false;
  }
  return true;
}

/* ---------------------------------------------------------- C++ runtime */

void *operator new(size_t size) {
  void *p = allocate_block(size ? size : 1, POOL_FLAG_NON_PAGED, true);
  if (!p) ExRaiseStatus(STATUS_INSUFFICIENT_RESOURCES);
  return p;
}
void *operator new[](size_t size) { return operator new(size); }
void operator delete(void *p) noexcept { free_block(p); }
void operator delete[](void *p) noexcept { operator delete(p); }
void operator delete(void *p, size_t) noexcept { operator delete(p); } /* also the TLV library's (ULONG_PTR) delete */
void operator delete[](void *p, size_t) noexcept { operator delete(p); }

namespace std {
[[noreturn]] void __cdecl _Xbad_alloc() { ExRaiseStatus(STATUS_INSUFFICIENT_RESOURCES); }
[[noreturn]] void __cdecl _Xinvalid_argument(const char *) { KeBugCheckEx(0xE2, 'NEKO', 2, 0, 0); }
[[noreturn]] void __cdecl _Xlength_error(const char *) { KeBugCheckEx(0xE2, 'NEKO', 3, 0, 0); }
[[noreturn]] void __cdecl _Xout_of_range(const char *) { KeBugCheckEx(0xE2, 'NEKO', 4, 0, 0); }
[[noreturn]] void __cdecl _Xoverflow_error(const char *) { KeBugCheckEx(0xE2, 'NEKO', 5, 0, 0); }
[[noreturn]] void __cdecl _Xruntime_error(const char *) { KeBugCheckEx(0xE2, 'NEKO', 6, 0, 0); }
[[noreturn]] void __cdecl _Xbad_function_call() { KeBugCheckEx(0xE2, 'NEKO', 7, 0, 0); }
} // namespace std

extern "C" [[noreturn]] void __cdecl _invalid_parameter_noinfo_noreturn() { KeBugCheckEx(0xE2, 'NEKO', 8, 0, 0); }
extern "C" void __cdecl _invalid_parameter_noinfo() {}

/* plat_snprintf */
int plat_snprintf(char *buf, size_t size, const char *fmt, ...) {
  va_list ap;
  va_start(ap, fmt);
  size_t remaining = 0;
  const NTSTATUS st = RtlStringCbVPrintfExA(buf, size, nullptr, &remaining, STRSAFE_IGNORE_NULLS, fmt, ap);
  va_end(ap);
  if (!NT_SUCCESS(st) && st != STATUS_BUFFER_OVERFLOW) return -1;
  return static_cast<int>(size - remaining);
}

/* More of what the library references with exceptions off. */
extern "C" [[noreturn]] void __cdecl _invoke_watson(const wchar_t *, const wchar_t *, const wchar_t *, unsigned int,
                                                    uintptr_t) {
  KeBugCheckEx(0xE2, 'NEKO', 9, 0, 0);
}
extern "C" [[noreturn]] void __cdecl abort() { KeBugCheckEx(0xE2, 'NEKO', 10, 0, 0); }
namespace stdext { class exception; }
namespace std { void(__cdecl *_Raise_handler)(const stdext::exception &) = nullptr; }

/* The WiFiCx TLV generator/parser allocates with an allocation context
 * (always 0 here): plain non-paged pool, NULL on failure. */
void *__cdecl operator new(size_t size, ULONG_PTR) noexcept {
  return allocate_block(size ? size : 1, POOL_FLAG_NON_PAGED, false);
}
void *__cdecl operator new[](size_t size, ULONG_PTR ctx) noexcept { return operator new(size, ctx); }

#include "kplat_glue.h"
void NekoGlueSetCard(volatile UCHAR *bar, ULONG barLength, USHORT vendor, USHORT device, USHORT subsystem,
                     WDFDMAENABLER dma) {
  g_neko_card.bar = bar;
  g_neko_card.bar_len = barLength;
  g_neko_card.vendor = vendor;
  g_neko_card.device = device;
  g_neko_card.subsystem = subsystem;
  g_neko_card.dma = dma;
}
void neko_run_close_ops();
void NekoGlueRunCloseOps() { neko_run_close_ops(); }
void NekoGlueCleanup() {
  neko_run_close_ops();
  if (g_firmware_dir.Buffer) ExFreePool(g_firmware_dir.Buffer);
  g_firmware_dir = {};
}

/* DriverEntry: firmware files sit beside the driver image. */
void NekoGlueSetDriverPath(PDRIVER_OBJECT driver) {
  UNICODE_STRING full{};
  if (!NT_SUCCESS(IoQueryFullDriverPath(driver, &full)) || !full.Buffer) return;
  USHORT n = full.Length / sizeof(WCHAR);
  while (n && full.Buffer[n - 1] != L'\\') n--;
  if (n > 1) {
    g_firmware_dir.Buffer = static_cast<PWCH>(ExAllocatePool2(POOL_FLAG_PAGED, n * sizeof(WCHAR), 'okeN'));
    if (g_firmware_dir.Buffer) {
      RtlCopyMemory(g_firmware_dir.Buffer, full.Buffer, (n - 1) * sizeof(WCHAR));
      g_firmware_dir.Length = g_firmware_dir.MaximumLength = static_cast<USHORT>((n - 1) * sizeof(WCHAR));
    }
  }
  ExFreePool(full.Buffer);
}
