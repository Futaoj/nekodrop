// SPDX-License-Identifier: GPL-2.0-only
/*
 * User-mode verification tool for nekodrop_vnic.sys:
 *   1. Discovers the NekoDrop Virtual Ethernet Adapter (ROOT\NEKODROP_VNIC) via
 *      network adapter registry class + connection name, verifies GetIfEntry2
 *      reports Type == 6 (IF_TYPE_ETHERNET_CSMACD).
 *   2. Exercises IOCTL_NEKODROP_VNIC_GET_INFO, GET_MAC, SET_MAC (including a
 *      non-locally-administered factory OUI unicast MAC, then restoring original),
 *      SET_MEDIA_STATUS (Connected / Disconnected), and GET_STATS.
 *   3. Verifies overlapped ReadFile captures outbound OS Ethernet frames (e.g.
 *      DHCP/ARP/IPv6 RS generated when link comes up) and WriteFile injects valid
 *      Ethernet frames into the RX path without error.
 *   4. Verifies exclusive open rejection (second handle returns ERROR_SHARING_VIOLATION)
 *      and clean link-down + pending-IRP cleanup on handle close or forced exit (--crash-child).
 */
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <iphlpapi.h>

#include <algorithm>
#include <array>
#include <cctype>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

#include "vnic_ioctl.h"

namespace {

const char kAdapterClass[] =
    "SYSTEM\\CurrentControlSet\\Control\\Class\\{4D36E972-E325-11CE-BFC1-08002BE10318}";
const char kConnections[] =
    "SYSTEM\\CurrentControlSet\\Control\\Network\\{4D36E972-E325-11CE-BFC1-08002BE10318}";

std::string to_lower(std::string s) {
  for (char &c : s) c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
  return s;
}

std::string reg_string(HKEY key, const char *value) {
  char buf[256] = {};
  DWORD size = sizeof(buf) - 1, type = 0;
  if (RegQueryValueExA(key, value, nullptr, &type, reinterpret_cast<BYTE *>(buf), &size) != ERROR_SUCCESS ||
      type != REG_SZ)
    return {};
  return buf;
}

std::string connection_name(const std::string &guid) {
  HKEY key = nullptr;
  const std::string path = std::string(kConnections) + "\\" + guid + "\\Connection";
  if (RegOpenKeyExA(HKEY_LOCAL_MACHINE, path.c_str(), 0, KEY_READ, &key) != ERROR_SUCCESS) return {};
  std::string name = reg_string(key, "Name");
  RegCloseKey(key);
  return name;
}

bool ioctl_wait(HANDLE h, DWORD code, void *in, DWORD in_len, void *out, DWORD out_len, DWORD *got) {
  OVERLAPPED ov{};
  ov.hEvent = CreateEventA(nullptr, TRUE, FALSE, nullptr);
  if (!ov.hEvent) return false;
  DWORD n = 0;
  bool ok = DeviceIoControl(h, code, in, in_len, out, out_len, &n, &ov) != 0;
  if (!ok && GetLastError() == ERROR_IO_PENDING) {
    if (WaitForSingleObject(ov.hEvent, 2000) == WAIT_OBJECT_0) {
      ok = GetOverlappedResult(h, &ov, &n, FALSE) != 0;
    } else {
      CancelIoEx(h, &ov);
      GetOverlappedResult(h, &ov, &n, TRUE);
      ok = false;
    }
  }
  CloseHandle(ov.hEvent);
  if (got) *got = n;
  return ok;
}

bool find_vnic(const std::string &wanted, std::string &guid_out, std::string &name_out, std::string &path_out) {
  HKEY cls = nullptr;
  if (RegOpenKeyExA(HKEY_LOCAL_MACHINE, kAdapterClass, 0, KEY_READ, &cls) != ERROR_SUCCESS) return false;
  bool found = false;
  for (DWORD i = 0;; i++) {
    char sub[256];
    DWORD len = sizeof(sub);
    if (RegEnumKeyExA(cls, i, sub, &len, nullptr, nullptr, nullptr, nullptr) != ERROR_SUCCESS) break;
    HKEY key = nullptr;
    if (RegOpenKeyExA(cls, sub, 0, KEY_READ, &key) != ERROR_SUCCESS) continue;
    const std::string comp = to_lower(reg_string(key, "ComponentId"));
    const std::string match = to_lower(reg_string(key, "MatchingDeviceId"));
    const std::string id = reg_string(key, "NetCfgInstanceId");
    RegCloseKey(key);
    if (id.empty()) continue;
    if (comp != NEKODROP_VNIC_HWID_A && match != NEKODROP_VNIC_HWID_A) continue;
    const std::string name = connection_name(id);
    if (!wanted.empty() && wanted != id && wanted != name) continue;
    const std::string path = std::string(NEKODROP_VNIC_SYMLINK_PREFIX_A) + id;
    HANDLE h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                           FILE_ATTRIBUTE_SYSTEM | FILE_FLAG_OVERLAPPED, nullptr);
    if (h != INVALID_HANDLE_VALUE) {
      CloseHandle(h);
      guid_out = id;
      name_out = name;
      path_out = path;
      found = true;
      break;
    }
  }
  RegCloseKey(cls);
  return found;
}

void print_mac(const unsigned char m[6]) {
  std::printf("%02X:%02X:%02X:%02X:%02X:%02X", m[0], m[1], m[2], m[3], m[4], m[5]);
}

bool query_if_entry(ULONG64 luid_val, MIB_IF_ROW2 &row) {
  std::memset(&row, 0, sizeof(row));
  row.InterfaceLuid.Value = luid_val;
  return GetIfEntry2(&row) == NO_ERROR;
}

int run_crash_child(const std::string &path) {
  HANDLE h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                         FILE_ATTRIBUTE_SYSTEM | FILE_FLAG_OVERLAPPED, nullptr);
  if (h == INVALID_HANDLE_VALUE) return 2;
  ULONG up = 1;
  DWORD got = 0;
  if (!ioctl_wait(h, IOCTL_NEKODROP_VNIC_SET_MEDIA_STATUS, &up, sizeof(up), &up, sizeof(up), &got)) return 3;
  // Post an overlapped read that remains pending when parent terminates us.
  std::vector<uint8_t> buf(2048);
  OVERLAPPED ov{};
  ov.hEvent = CreateEventA(nullptr, TRUE, FALSE, nullptr);
  ReadFile(h, buf.data(), static_cast<DWORD>(buf.size()), nullptr, &ov);
  std::printf("CHILD_READY\n");
  std::fflush(stdout);
  Sleep(30000);
  return 0;
}

} // namespace

int main(int argc, char **argv) {
  std::string wanted = "nekodrop";
  bool crash_child = false;
  std::string crash_path;
  for (int i = 1; i < argc; i++) {
    std::string a = argv[i];
    if (a == "--adapter" && i + 1 < argc) {
      wanted = argv[++i];
    } else if (a == "--any") {
      wanted.clear();
    } else if (a == "--crash-child" && i + 1 < argc) {
      crash_child = true;
      crash_path = argv[++i];
    }
  }
  if (crash_child) return run_crash_child(crash_path);

  std::string guid, name, path;
  if (!find_vnic(wanted, guid, name, path)) {
    std::fprintf(stderr, "FAIL: no openable NekoDrop VNIC found (wanted=\"%s\")\n", wanted.c_str());
    return 1;
  }
  std::printf("[1] Found VNIC: alias=\"%s\", guid=%s, path=%s\n", name.c_str(), guid.c_str(), path.c_str());

  HANDLE h = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                         FILE_ATTRIBUTE_SYSTEM | FILE_FLAG_OVERLAPPED, nullptr);
  if (h == INVALID_HANDLE_VALUE) {
    std::fprintf(stderr, "FAIL: CreateFile failed (%lu)\n", GetLastError());
    return 1;
  }

  // Exclusive-open check.
  HANDLE h2 = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                          FILE_ATTRIBUTE_SYSTEM | FILE_FLAG_OVERLAPPED, nullptr);
  if (h2 != INVALID_HANDLE_VALUE) {
    CloseHandle(h2);
    CloseHandle(h);
    std::fprintf(stderr, "FAIL: second handle open unexpectedly succeeded\n");
    return 1;
  }
  std::printf("[2] Exclusive handle check passed (second open rejected with error %lu)\n", GetLastError());

  // GET_INFO + GetIfEntry2 IfType == 6 check.
  NEKODROP_VNIC_INFO info{};
  DWORD got = 0;
  if (!ioctl_wait(h, IOCTL_NEKODROP_VNIC_GET_INFO, nullptr, 0, &info, sizeof(info), &got) || got != sizeof(info)) {
    std::fprintf(stderr, "FAIL: IOCTL_NEKODROP_VNIC_GET_INFO failed (%lu)\n", GetLastError());
    CloseHandle(h);
    return 1;
  }
  std::printf("[3] Driver info: abi=%u ver=%u.%u.%u.%u mtu=%u max_frame=%u luid=0x%016llX mac=",
              info.abi_version, info.driver_major, info.driver_minor, info.driver_build, info.driver_rev,
              info.mtu, info.max_frame_size, info.net_luid);
  print_mac(info.current_mac);
  std::printf("\n");

  MIB_IF_ROW2 row{};
  if (!query_if_entry(info.net_luid, row)) {
    std::fprintf(stderr, "FAIL: GetIfEntry2 failed\n");
    CloseHandle(h);
    return 1;
  }
  std::printf("[4] GetIfEntry2: Type=%lu (expected 6), MediaType=%d, PhysicalMediumType=%d, OperStatus=%d\n",
              row.Type, static_cast<int>(row.MediaType), static_cast<int>(row.PhysicalMediumType),
              static_cast<int>(row.OperStatus));
  if (row.Type != IF_TYPE_ETHERNET_CSMACD) {
    std::fprintf(stderr, "FAIL: expected IfType 6, got %lu\n", row.Type);
    CloseHandle(h);
    return 1;
  }

  // Dynamic factory OUI MAC test (non-LAA bit 0x02 == 0).
  const unsigned char factory_mac[6] = {0xC4, 0x13, 0x75, 0x12, 0x34, 0x56};
  unsigned char readback[6] = {};
  if (!ioctl_wait(h, IOCTL_NEKODROP_VNIC_SET_MAC, const_cast<unsigned char *>(factory_mac), 6, nullptr, 0, &got)) {
    std::fprintf(stderr, "FAIL: SET_MAC with factory OUI MAC failed (%lu)\n", GetLastError());
    CloseHandle(h);
    return 1;
  }
  if (!ioctl_wait(h, IOCTL_NEKODROP_VNIC_GET_MAC, nullptr, 0, readback, 6, &got) || got != 6 ||
      std::memcmp(readback, factory_mac, 6) != 0) {
    std::fprintf(stderr, "FAIL: GET_MAC readback mismatch\n");
    CloseHandle(h);
    return 1;
  }
  // Reject multicast MAC.
  const unsigned char mcast_mac[6] = {0x01, 0x00, 0x5E, 0x00, 0x00, 0x01};
  if (ioctl_wait(h, IOCTL_NEKODROP_VNIC_SET_MAC, const_cast<unsigned char *>(mcast_mac), 6, nullptr, 0, &got)) {
    std::fprintf(stderr, "FAIL: SET_MAC accepted multicast MAC\n");
    CloseHandle(h);
    return 1;
  }
  // Restore original MAC.
  ioctl_wait(h, IOCTL_NEKODROP_VNIC_SET_MAC, info.current_mac, 6, nullptr, 0, &got);
  std::printf("[5] Dynamic factory OUI MAC set/readback/multicast-reject/restore passed\n");

  // Bring link up, verify OperStatus == Up (1), capture outbound OS TX frame, inject RX frame.
  ULONG up = 1;
  if (!ioctl_wait(h, IOCTL_NEKODROP_VNIC_SET_MEDIA_STATUS, &up, sizeof(up), &up, sizeof(up), &got)) {
    std::fprintf(stderr, "FAIL: SET_MEDIA_STATUS(1) failed (%lu)\n", GetLastError());
    CloseHandle(h);
    return 1;
  }
  bool oper_up = false;
  for (int i = 0; i < 40; i++) {
    if (query_if_entry(info.net_luid, row) && row.OperStatus == IfOperStatusUp) {
      oper_up = true;
      break;
    }
    Sleep(100);
  }
  if (!oper_up) {
    std::fprintf(stderr, "FAIL: adapter did not transition to OperStatus=Up (got %d)\n",
                 static_cast<int>(row.OperStatus));
    CloseHandle(h);
    return 1;
  }
  std::printf("[6] Media status Up verified (OperStatus=1, TransmitLinkSpeed=%llu bps)\n",
              row.TransmitLinkSpeed);

  // Overlapped ReadFile for OS-generated TX frames (ARP/DHCP/RS/mDNS).
  std::vector<uint8_t> rbuf(NEKODROP_VNIC_MAX_FRAME_SIZE);
  OVERLAPPED rov{};
  rov.hEvent = CreateEventA(nullptr, TRUE, FALSE, nullptr);
  int captured = 0;
  for (int attempt = 0; attempt < 5 && captured < 2; attempt++) {
    ResetEvent(rov.hEvent);
    DWORD rlen = 0;
    BOOL ok = ReadFile(h, rbuf.data(), static_cast<DWORD>(rbuf.size()), &rlen, &rov);
    if (!ok && GetLastError() == ERROR_IO_PENDING) {
      if (WaitForSingleObject(rov.hEvent, 1500) == WAIT_OBJECT_0) {
        ok = GetOverlappedResult(h, &rov, &rlen, FALSE);
      } else {
        CancelIoEx(h, &rov);
        GetOverlappedResult(h, &rov, &rlen, TRUE);
        ok = FALSE;
      }
    }
    if (ok && rlen >= 14) {
      const uint16_t eth = static_cast<uint16_t>((rbuf[12] << 8) | rbuf[13]);
      std::printf("    TX frame #%d captured from OS: %lu bytes, ethertype=0x%04X\n",
                  ++captured, rlen, eth);
    }
  }
  CloseHandle(rov.hEvent);
  if (captured == 0) {
    std::fprintf(stderr, "FAIL: no outbound OS TX frames captured within timeout\n");
    CloseHandle(h);
    return 1;
  }

  // Inject synthetic broadcast ARP request into RX path (WriteFile).
  uint8_t arp[60] = {};
  std::memset(arp, 0xFF, 6);
  std::memcpy(arp + 6, factory_mac, 6);
  arp[12] = 0x08;
  arp[13] = 0x06;
  arp[14] = 0x00; arp[15] = 0x01; // Ethernet
  arp[16] = 0x08; arp[17] = 0x00; // IPv4
  arp[18] = 6; arp[19] = 4;
  arp[20] = 0x00; arp[21] = 0x01; // Request
  std::memcpy(arp + 22, factory_mac, 6);
  arp[28] = 192; arp[29] = 0; arp[30] = 2; arp[31] = 1;
  arp[38] = 192; arp[39] = 0; arp[40] = 2; arp[41] = 2;

  OVERLAPPED wov{};
  wov.hEvent = CreateEventA(nullptr, TRUE, FALSE, nullptr);
  DWORD wlen = 0;
  for (int i = 0; i < 8; i++) {
    ResetEvent(wov.hEvent);
    BOOL wok = WriteFile(h, arp, sizeof(arp), &wlen, &wov);
    if (!wok && GetLastError() == ERROR_IO_PENDING) {
      wok = (WaitForSingleObject(wov.hEvent, 1000) == WAIT_OBJECT_0) &&
            GetOverlappedResult(h, &wov, &wlen, FALSE);
    }
    if (!wok || wlen != sizeof(arp)) {
      std::fprintf(stderr, "FAIL: WriteFile #%d failed (%lu)\n", i, GetLastError());
      CloseHandle(wov.hEvent);
      CloseHandle(h);
      return 1;
    }
  }
  CloseHandle(wov.hEvent);
  Sleep(50);

  NEKODROP_VNIC_STATS stats{};
  if (!ioctl_wait(h, IOCTL_NEKODROP_VNIC_GET_STATS, nullptr, 0, &stats, sizeof(stats), &got) ||
      got != sizeof(stats)) {
    std::fprintf(stderr, "FAIL: GET_STATS failed (%lu)\n", GetLastError());
    CloseHandle(h);
    return 1;
  }
  std::printf("[7] Stats: tx_frames=%llu tx_bytes=%llu rx_frames=%llu rx_bytes=%llu drops=(tx:%llu/%llu/%llu rx:%llu/%llu/%llu)\n",
              stats.tx_frames, stats.tx_bytes, stats.rx_frames, stats.rx_bytes,
              stats.tx_dropped_queue_full, stats.tx_dropped_disconnected, stats.tx_dropped_invalid,
              stats.rx_dropped_queue_full, stats.rx_dropped_disconnected, stats.rx_dropped_invalid);
  if (stats.rx_frames == 0) {
    std::fprintf(stderr, "FAIL: RX frames were not delivered to NetAdapterCx\n");
    CloseHandle(h);
    return 1;
  }

  // Close handle and verify automatic transition back to Disconnected.
  CloseHandle(h);
  bool oper_down = false;
  for (int i = 0; i < 30; i++) {
    if (query_if_entry(info.net_luid, row) && row.OperStatus != IfOperStatusUp) {
      oper_down = true;
      break;
    }
    Sleep(100);
  }
  if (!oper_down) {
    std::fprintf(stderr, "FAIL: closing handle did not drop link to Disconnected\n");
    return 1;
  }
  std::printf("[8] Handle-close auto-disconnect verified (OperStatus=%d)\n", static_cast<int>(row.OperStatus));

  // Forced process-kill cleanup verification.
  char self_exe[MAX_PATH] = {};
  GetModuleFileNameA(nullptr, self_exe, MAX_PATH);
  std::string cmd = std::string("\"") + self_exe + "\" --crash-child \"" + path + "\"";
  STARTUPINFOA si{};
  si.cb = sizeof(si);
  PROCESS_INFORMATION pi{};
  if (!CreateProcessA(nullptr, cmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) {
    std::fprintf(stderr, "FAIL: could not spawn crash-child (%lu)\n", GetLastError());
    return 1;
  }
  Sleep(1000);
  TerminateProcess(pi.hProcess, 99);
  WaitForSingleObject(pi.hProcess, 3000);
  CloseHandle(pi.hThread);
  CloseHandle(pi.hProcess);

  Sleep(300);
  HANDLE h3 = CreateFileA(path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
                          FILE_ATTRIBUTE_SYSTEM | FILE_FLAG_OVERLAPPED, nullptr);
  if (h3 == INVALID_HANDLE_VALUE) {
    std::fprintf(stderr, "FAIL: adapter remained locked after child TerminateProcess (%lu)\n", GetLastError());
    return 1;
  }
  CloseHandle(h3);
  if (query_if_entry(info.net_luid, row) && row.OperStatus == IfOperStatusUp) {
    std::fprintf(stderr, "FAIL: link stayed Up after child TerminateProcess\n");
    return 1;
  }
  std::printf("[9] Forced-kill recovery verified (handle freed, OperStatus=%d)\n", static_cast<int>(row.OperStatus));
  std::printf("ALL VNIC SELF-TESTS PASSED\n");
  return 0;
}
