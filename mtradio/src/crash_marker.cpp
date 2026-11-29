// SPDX-License-Identifier: GPL-2.0-only
#include "crash_marker.h"

#include <windows.h>
#include <aclapi.h>
#include <sddl.h>
#include <shlobj.h>

#include <cstdint>
#include <string>

namespace {
struct Handle {
  HANDLE value;
  ~Handle() { if (value != INVALID_HANDLE_VALUE) CloseHandle(value); }
};

struct Descriptor {
  PSECURITY_DESCRIPTOR value = nullptr;
  ~Descriptor() { LocalFree(value); }
};

bool trusted(PSID sid) {
  return sid && (IsWellKnownSid(sid, WinLocalSystemSid) || IsWellKnownSid(sid, WinBuiltinAdministratorsSid));
}

bool private_object(HANDLE handle, bool directory, BY_HANDLE_FILE_INFORMATION &info) {
  if (handle == INVALID_HANDLE_VALUE || !GetFileInformationByHandle(handle, &info) ||
      (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) ||
      bool(info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != directory ||
      (!directory && info.nNumberOfLinks != 1)) return false;
  Descriptor descriptor;
  PSID owner = nullptr;
  PACL acl = nullptr;
  if (GetSecurityInfo(handle, SE_FILE_OBJECT, OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION,
                      &owner, nullptr, &acl, nullptr, &descriptor.value) != ERROR_SUCCESS ||
      !trusted(owner) || !acl) return false;
  for (DWORD i = 0; i < acl->AceCount; ++i) {
    void *raw = nullptr;
    if (!GetAce(acl, i, &raw)) return false;
    const auto *header = static_cast<ACE_HEADER *>(raw);
    if (header->AceType == ACCESS_DENIED_ACE_TYPE) continue;
    if (header->AceType != ACCESS_ALLOWED_ACE_TYPE ||
        !trusted(&static_cast<ACCESS_ALLOWED_ACE *>(raw)->SidStart)) return false;
  }
  return true;
}

bool marker(bool write) {
  PWSTR base = nullptr;
  if (FAILED(SHGetKnownFolderPath(FOLDERID_ProgramData, KF_FLAG_DEFAULT, nullptr, &base))) return false;
  const std::wstring dir = std::wstring(base) + L"\\nekodrop";
  CoTaskMemFree(base);
  Descriptor security;
  if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
          L"O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)", SDDL_REVISION_1, &security.value, nullptr)) return false;
  SECURITY_ATTRIBUTES attrs{sizeof(attrs), security.value, FALSE};
  if (write && !CreateDirectoryW(dir.c_str(), &attrs) && GetLastError() != ERROR_ALREADY_EXISTS) return false;

  // Pin the checked directory while opening its child. Open both objects themselves,
  // and request no delete sharing, so neither name can be redirected during use.
  const Handle parent{CreateFileW(dir.c_str(), READ_CONTROL | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                  nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr)};
  BY_HANDLE_FILE_INFORMATION info{};
  if (!private_object(parent.value, true, info)) return false;
  const std::wstring path = dir + L"\\mt7902-station-crash";
  const Handle file{CreateFileW(path.c_str(), READ_CONTROL | FILE_READ_ATTRIBUTES | (write ? FILE_WRITE_ATTRIBUTES : 0),
                                FILE_SHARE_READ, &attrs, write ? OPEN_ALWAYS : OPEN_EXISTING,
                                FILE_FLAG_OPEN_REPARSE_POINT, nullptr)};
  if (!private_object(file.value, false, info)) return false;
  FILETIME now;
  GetSystemTimeAsFileTime(&now);
  if (write) return SetFileTime(file.value, nullptr, nullptr, &now) != FALSE;
  const auto ticks = [](FILETIME t) { return (uint64_t(t.dwHighDateTime) << 32) | t.dwLowDateTime; };
  return ticks(now) >= ticks(info.ftLastWriteTime) &&
         ticks(now) - ticks(info.ftLastWriteTime) < 30ull * 60 * 10000000;
}
}

bool recent_station_crash() { return marker(false); }
bool record_station_crash() { return marker(true); }
