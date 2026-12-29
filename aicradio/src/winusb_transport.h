// SPDX-License-Identifier: GPL-2.0-only
// Native Windows WinUSB transport for AIC8800DC (no external libusb DLL needed).
#pragma once

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

struct WinUsbEndpoints {
  uint8_t bulk_in = 0;
  uint16_t bulk_in_max_pkt = 512;
  uint8_t msg_in = 0;
  uint16_t msg_in_max_pkt = 512;
  uint8_t bulk_out = 0;
  uint16_t bulk_out_max_pkt = 512;
  uint8_t msg_out = 0;
  uint16_t msg_out_max_pkt = 512;
};

using RxPacketCallback = std::function<void(const uint8_t *data, size_t len, uint8_t ep)>;
using RxErrorCallback = std::function<void(uint8_t ep, uint32_t win32_err, const std::string &msg)>;

class WinUsbTransport {
 public:
  WinUsbTransport() = default;
  ~WinUsbTransport();

  WinUsbTransport(const WinUsbTransport &) = delete;
  WinUsbTransport &operator=(const WinUsbTransport &) = delete;

  // Discovers the present USB device matching vid:pid, reads its registered
  // WinUSB DeviceInterfaceGUID(s) (works with both Zadig and custom INF),
  // opens the device, and enumerates Bulk IN/OUT endpoints.
  bool open(uint16_t vid, uint16_t pid, std::string &err);
  void close();

  bool is_open() const { return winusb_handle_ != nullptr; }
  bool rx_failed() const { return rx_failed_.load(); }
  const WinUsbEndpoints &endpoints() const { return eps_; }
  const std::string &device_path() const { return device_path_; }
  const std::string &instance_id() const { return instance_id_; }

  // Starts background reader thread(s) for bulk_in (and msg_in if present).
  bool start_rx(RxPacketCallback cb, std::string &err, RxErrorCallback err_cb = {});
  void stop_rx();

  // Synchronous Bulk OUT writes (with ZLP enabled on pipe).
  bool write_msg(const uint8_t *data, size_t len, uint32_t timeout_ms, std::string &err);
  bool write_data(const uint8_t *data, size_t len, uint32_t timeout_ms, std::string &err);

 private:
  bool write_pipe_sync(uint8_t ep, uint16_t max_pkt, const uint8_t *data, size_t len,
                       uint32_t timeout_ms, std::string &err);
  void rx_loop(uint8_t ep, size_t buf_size);

  void *dev_handle_ = nullptr;    // HANDLE (INVALID_HANDLE_VALUE when closed)
  void *winusb_handle_ = nullptr; // WINUSB_INTERFACE_HANDLE
  WinUsbEndpoints eps_{};
  std::string device_path_;
  std::string instance_id_;

  std::mutex msg_tx_mtx_;
  std::mutex data_tx_mtx_;

  std::atomic<bool> rx_running_{false};
  std::atomic<bool> rx_failed_{false};
  RxPacketCallback rx_cb_;
  RxErrorCallback rx_err_cb_;
  std::thread bulk_in_thread_;
  std::thread msg_in_thread_;
};
