// SPDX-License-Identifier: GPL-2.0-only
#include "rtw89_proxy.h"

#include <setupapi.h>

#include <cwchar>
#include <limits>
#include <string>
#include <vector>

namespace {

uint16_t id_field(const wchar_t *instance, const wchar_t *key) {
  const size_t key_len = std::wcslen(key);
  for (const wchar_t *at = instance; *at != L'\0'; ++at) {
    if (_wcsnicmp(at, key, key_len) != 0) continue;
    wchar_t *end = nullptr;
    const unsigned long value = std::wcstoul(at + key_len, &end, 16);
    if (end != at + key_len) return static_cast<uint16_t>(value);
  }
  return 0;
}

/* SUBSYS_892210EC stores the subsystem device in its high half. */
uint16_t subsystem_device(const wchar_t *instance) {
  const size_t key_len = 7;
  for (const wchar_t *at = instance; *at != L'\0'; ++at) {
    if (_wcsnicmp(at, L"SUBSYS_", key_len) != 0) continue;
    wchar_t *end = nullptr;
    const unsigned long both = std::wcstoul(at + key_len, &end, 16);
    if (end != at + key_len) return static_cast<uint16_t>(both >> 16);
  }
  return 0;
}

std::string error_text(const char *what, DWORD code) {
  return std::string(what) + " (error " +
         std::to_string(static_cast<unsigned long>(code)) + ")";
}

} // namespace

Rtw89Proxy::~Rtw89Proxy() { close(); }

void Rtw89Proxy::close() {
  if (!_handle) return;
  if (!CloseHandle(reinterpret_cast<HANDLE>(_handle))) _failed = true;
  _handle = nullptr;
}

bool Rtw89Proxy::open(std::string &error) {
  close();
  _vendor = 0;
  _device = 0;
  _subsystem = 0;
  _bar_len = 0;
  _failed = false;
  error.clear();

  const GUID *interface_guid = &GUID_DEVINTERFACE_WINAWDL_REGPROXY;
  HDEVINFO set = SetupDiGetClassDevsW(
      interface_guid, nullptr, nullptr, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
  if (set == INVALID_HANDLE_VALUE) {
    error = error_text("register-proxy interface enumeration failed",
                       GetLastError());
    _failed = true;
    return false;
  }

  HANDLE handle = INVALID_HANDLE_VALUE;
  DWORD last_error = ERROR_NOT_FOUND;
  bool matched = false;
  for (DWORD index = 0;; ++index) {
    SP_DEVICE_INTERFACE_DATA data{};
    data.cbSize = sizeof(data);
    if (!SetupDiEnumDeviceInterfaces(set, nullptr, interface_guid, index,
                                     &data)) {
      const DWORD enum_error = GetLastError();
      if (enum_error != ERROR_NO_MORE_ITEMS && last_error == ERROR_NOT_FOUND)
        last_error = enum_error;
      break;
    }

    DWORD detail_size = 0;
    SetupDiGetDeviceInterfaceDetailW(set, &data, nullptr, 0, &detail_size,
                                     nullptr);
    if (detail_size < sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W)) continue;

    std::vector<uint8_t> storage(detail_size);
    auto *detail = reinterpret_cast<SP_DEVICE_INTERFACE_DETAIL_DATA_W *>(
        storage.data());
    detail->cbSize = sizeof(*detail);
    SP_DEVINFO_DATA devinfo{};
    devinfo.cbSize = sizeof(devinfo);
    wchar_t instance[MAX_DEVICE_ID_LEN] = {};
    if (!SetupDiGetDeviceInterfaceDetailW(set, &data, detail, detail_size,
                                          nullptr, &devinfo) ||
        !SetupDiGetDeviceInstanceIdW(set, &devinfo, instance,
                                     MAX_DEVICE_ID_LEN,
                                     nullptr)) {
      last_error = GetLastError();
      continue;
    }

    const uint16_t vendor = id_field(instance, L"VEN_");
    const uint16_t device = id_field(instance, L"DEV_");
    if (vendor != 0x10ECu || device != 0x8922u) continue;
    matched = true;

    HANDLE candidate = CreateFileW(
        detail->DevicePath, GENERIC_READ | GENERIC_WRITE, 0, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (candidate == INVALID_HANDLE_VALUE) {
      last_error = GetLastError();
      continue;
    }

    REGPROXY_INFO info{};
    DWORD returned = 0;
    const BOOL info_ok = DeviceIoControl(
        candidate, IOCTL_REGPROXY_GET_INFO, nullptr, 0, &info, sizeof(info),
        &returned, nullptr);
    if (!info_ok) {
      last_error = GetLastError();
      CloseHandle(candidate);
      continue;
    }
    if (returned < sizeof(info)) {
      last_error = ERROR_INSUFFICIENT_BUFFER;
      CloseHandle(candidate);
      continue;
    }
    if (info.version != REGPROXY_VERSION) {
      last_error = ERROR_REVISION_MISMATCH;
      CloseHandle(candidate);
      continue;
    }

    handle = candidate;
    _vendor = vendor;
    _device = device;
    _subsystem = subsystem_device(instance);
    _bar_len = info.bar_len;
    break;
  }

  SetupDiDestroyDeviceInfoList(set);
  if (handle == INVALID_HANDLE_VALUE) {
    _failed = true;
    if (!matched) {
      error = "no register-proxy interface for PCI 10EC:8922";
    } else {
      error = error_text("matching register-proxy interface is not openable",
                         last_error);
    }
    return false;
  }

  _handle = handle;
  return true;
}

bool Rtw89Proxy::batch(std::span<REGPROXY_OP> ops) {
  if (!_handle) {
    _failed = true;
    SetLastError(ERROR_INVALID_HANDLE);
    return false;
  }
  if (ops.empty() || ops.size() > REGPROXY_MAX_OPS ||
      ops.size_bytes() > std::numeric_limits<DWORD>::max()) {
    _failed = true;
    SetLastError(ERROR_INVALID_PARAMETER);
    return false;
  }

  const DWORD bytes = static_cast<DWORD>(ops.size_bytes());
  DWORD returned = 0;
  if (!DeviceIoControl(reinterpret_cast<HANDLE>(_handle), IOCTL_REGPROXY_BATCH,
                       ops.data(), bytes, ops.data(), bytes, &returned,
                       nullptr)) {
    _failed = true;
    return false;
  }
  if (returned != bytes) {
    _failed = true;
    SetLastError(ERROR_BAD_LENGTH);
    return false;
  }
  return true;
}

bool Rtw89Proxy::set_close_ops(std::span<const REGPROXY_OP> ops) {
  if (!_handle || ops.size() > REGPROXY_MAX_CLOSE_OPS ||
      ops.size_bytes() > std::numeric_limits<DWORD>::max()) {
    _failed = true;
    return false;
  }

  const DWORD bytes = static_cast<DWORD>(ops.size_bytes());
  DWORD returned = 0;
  auto *data = const_cast<REGPROXY_OP *>(ops.data());
  if (!DeviceIoControl(reinterpret_cast<HANDLE>(_handle),
                       IOCTL_REGPROXY_SET_CLOSE_OPS, data, bytes, nullptr, 0,
                       &returned, nullptr)) {
    _failed = true;
    return false;
  }
  return true;
}

bool Rtw89Proxy::one(uint32_t offset, uint32_t value, uint8_t width,
                     uint8_t kind, uint32_t *read_value) {
  REGPROXY_OP op{};
  op.offset = offset;
  op.value = value;
  op.width = width;
  op.kind = kind;
  if (!batch(std::span<REGPROXY_OP>(&op, 1))) return false;
  if (read_value) *read_value = op.value;
  return true;
}

uint8_t Rtw89Proxy::read8(uint32_t offset) {
  uint32_t value = UINT8_MAX;
  one(offset, 0, 1, REGPROXY_READ, &value);
  return static_cast<uint8_t>(value);
}

uint16_t Rtw89Proxy::read16(uint32_t offset) {
  uint32_t value = UINT16_MAX;
  one(offset, 0, 2, REGPROXY_READ, &value);
  return static_cast<uint16_t>(value);
}

uint32_t Rtw89Proxy::read32(uint32_t offset) {
  uint32_t value = UINT32_MAX;
  one(offset, 0, 4, REGPROXY_READ, &value);
  return value;
}

bool Rtw89Proxy::write8(uint32_t offset, uint8_t value) {
  return one(offset, value, 1, REGPROXY_WRITE, nullptr);
}

bool Rtw89Proxy::write16(uint32_t offset, uint16_t value) {
  return one(offset, value, 2, REGPROXY_WRITE, nullptr);
}

bool Rtw89Proxy::write32(uint32_t offset, uint32_t value) {
  return one(offset, value, 4, REGPROXY_WRITE, nullptr);
}

bool Rtw89Proxy::set8(uint32_t offset, uint8_t bits) {
  return one(offset, bits, 1, REGPROXY_SET_BITS, nullptr);
}

bool Rtw89Proxy::set16(uint32_t offset, uint16_t bits) {
  return one(offset, bits, 2, REGPROXY_SET_BITS, nullptr);
}

bool Rtw89Proxy::set32(uint32_t offset, uint32_t bits) {
  return one(offset, bits, 4, REGPROXY_SET_BITS, nullptr);
}

bool Rtw89Proxy::clear8(uint32_t offset, uint8_t bits) {
  return one(offset, bits, 1, REGPROXY_CLEAR_BITS, nullptr);
}

bool Rtw89Proxy::clear16(uint32_t offset, uint16_t bits) {
  return one(offset, bits, 2, REGPROXY_CLEAR_BITS, nullptr);
}

bool Rtw89Proxy::clear32(uint32_t offset, uint32_t bits) {
  return one(offset, bits, 4, REGPROXY_CLEAR_BITS, nullptr);
}
