// SPDX-License-Identifier: GPL-2.0-only
/* khal.h over IwxDevice. Built in the C++-library group (NEKO_KERNEL). */
#include "plat.h"
#include "iwx.h"
#include "khal.h"
#include "resource_guard.h"

#include <cstring>

namespace {
IwxDevice *g_dev;
KhalLogCallback g_log;
KhalRxCallback g_rx;
void *g_rx_ctx;
KhalTxStatusCallback g_txs;
void *g_txs_ctx;
HalResourceGuard g_resource_guard;

/* The MSVC containers require allocating new to return storage or transfer
 * control. Keep the handler outside their C++ frames. On exhaustion, discard
 * the hardware instance as a whole: SEH cannot unwind its C++ temporaries.
 * A nested RX callback first returns to the WDI glue to complete its request,
 * then propagates the failure at the callback boundary below. */
template<class F, class R>
R guarded(const F &work, R failure) {
  PAGED_CODE();
  return g_resource_guard.run(work, failure, [] { g_dev = nullptr; }, [] {
    NekoGlueRunCloseOps();
    neko_release_dma_buffers();
    neko_discard_hal_allocations();
    if (g_log) g_log("hardware stopped: out of pool memory");
  });
}

TxRate legacy(unsigned mbps_x2) {
  TxRate r;
  r.kind = TxRate::Legacy;
  r.mbps_x2 = mbps_x2;
  return r;
}

void copy_error(char *dst, size_t len, const std::string &src) {
  if (!dst || !len) return;
  const size_t n = src.size() < len - 1 ? src.size() : len - 1;
  std::memcpy(dst, src.data(), n);
  dst[n] = 0;
}
} // namespace

static bool open_device(uint8_t channel, const char *country, KhalLogCallback log, char *error, size_t error_len) {
  g_log = log;
  g_dev = new IwxDevice([](const std::string &line) {
    if (g_log) g_log(line.c_str());
  });
  IwxDevice::Options opt;
  opt.firmware_dir = ""; /* plat_read_file resolves names under NEKO_FIRMWARE_DIR */
  opt.country = country && country[0] ? country : "ZZ";
  opt.mac_type = IwxDevice::MacType::Listener;
  std::string err;
  if (!g_dev->open(opt, err)) {
    copy_error(error, error_len, err);
    delete g_dev;
    g_dev = nullptr;
    return false;
  }
  g_dev->set_rx_handler([](const RxFrame &f) {
    if (!g_rx) return;
    KhalRx k{f.data, f.len, f.dbm, f.channel, f.status, f.mic_stripped, f.rate_n_flags};
    g_rx(g_rx_ctx, &k);
    if (g_resource_guard.failed()) ExRaiseStatus(STATUS_INSUFFICIENT_RESOURCES);
  });
  g_dev->set_tx_status_handler([](unsigned slot, bool acked) {
    if (g_txs) g_txs(g_txs_ctx, slot, acked);
    if (g_resource_guard.failed()) ExRaiseStatus(STATUS_INSUFFICIENT_RESOURCES);
  });
  /* The listener answers to its own random locally administered address;
   * AWDL sets the real one later. */
  uint8_t addr[6];
  std::memcpy(addr, g_dev->hw_address().data(), 6);
  addr[0] = static_cast<uint8_t>((addr[0] | 0x02) & 0xfe);
  addr[5] ^= 0x5a;
  if (!g_dev->start_monitor(channel, channel > 14 ? 80 : 20, addr)) {
    copy_error(error, error_len, "the listener could not start");
    delete g_dev;
    g_dev = nullptr;
    return false;
  }
  return true;
}

bool khal_open(uint8_t channel, const char *country, KhalLogCallback log, char *error, size_t error_len) {
  khal_close();
  /* Pre-fill the error without allocating. The normal error path replaces it. */
  if (error && error_len) {
    static constexpr char msg[] = "out of memory";
    const size_t count = error_len < sizeof(msg) ? error_len - 1 : sizeof(msg) - 1;
    std::memcpy(error, msg, count);
    error[count] = 0;
  }
  return guarded([&] { return open_device(channel, country, log, error, error_len); }, false);
}

void khal_close() {
  if (!g_dev) return;
  /* IwxDevice's destructor stops the card before destroying its DMA pool. */
  guarded([] { delete g_dev; g_dev = nullptr; return true; }, false);
}

bool khal_is_open() { return g_dev != nullptr; }

void khal_info(KhalInfo *info) {
  std::memset(info, 0, sizeof(*info));
  if (!g_dev) return;
  std::memcpy(info->hw_address, g_dev->hw_address().data(), 6);
}

void khal_set_rx(KhalRxCallback cb, void *ctx) {
  g_rx = cb;
  g_rx_ctx = ctx;
}

int khal_poll() { return g_dev ? guarded([] { return g_dev->poll(); }, 0) : 0; }
void khal_check_health() { if (g_dev) guarded([] { g_dev->check_health(); return true; }, false); }
bool khal_healthy() { return g_dev && g_dev->healthy(); }

bool khal_set_channel(uint8_t channel, unsigned width_mhz) {
  return g_dev && guarded([&] { return g_dev->set_channel(channel, width_mhz); }, false);
}
uint8_t khal_channel() { return g_dev ? g_dev->channel() : 0; }
bool khal_set_promiscuous(bool on) { return g_dev && guarded([&] { return g_dev->set_promiscuous(on); }, false); }
bool khal_set_listener_address(const uint8_t address[6]) {
  return g_dev && guarded([&] { return g_dev->set_address(address); }, false);
}
bool khal_listener_transmit(const uint8_t *frame, size_t len, unsigned mbps_x2) {
  return g_dev && guarded([&] { return g_dev->transmit(frame, len, legacy(mbps_x2)); }, false);
}
uint32_t khal_channel_flags(uint8_t channel) { return g_dev ? g_dev->channel_flags(channel) : 0; }
bool khal_set_country(const char alpha2[3]) {
  return g_dev && guarded([&] { return g_dev->set_country(std::string(alpha2, 2)); }, false);
}

static StaParams to_params(const KhalSta *s) {
  StaParams p{};
  std::memcpy(p.bssid, s->bssid, 6);
  std::memcpy(p.addr, s->addr, 6);
  p.channel = s->channel;
  p.width = s->width ? s->width : 20;
  p.beacon_int = s->beacon_int ? s->beacon_int : 100;
  p.ht = s->ht;
  p.vht = s->vht;
  p.mimo = s->mimo;
  return p;
}

bool khal_sta_join(const KhalSta *sta) {
  return g_dev && guarded([&] { return g_dev->sta_join(to_params(sta)); }, false);
}

bool khal_sta_associated(const KhalSta *agreed, uint16_t aid, uint8_t dtim) {
  if (!g_dev) return false;
  g_dev->sta_join_update(to_params(agreed));
  return guarded([&] { return g_dev->sta_associated(aid, dtim); }, false);
}

bool khal_sta_rate_control() { return g_dev && guarded([] { return g_dev->sta_rate_control(); }, false); }
bool khal_sta_set_key(bool group, unsigned index, const uint8_t key[16]) {
  return g_dev && guarded([&] { return g_dev->sta_set_key(group, index, key); }, false);
}

bool khal_sta_transmit(const uint8_t *frame, size_t len, bool encrypt, bool mgmt) {
  if (!g_dev) return false;
  TxRate r;
  if (mgmt || !g_dev->sta_tlc()) {
    const bool g5 = g_dev->sta_params().channel > 14;
    r = legacy(g5 ? 12 : 2); /* 6 Mb/s OFDM, or 1 Mb/s CCK on 2.4 GHz */
  } else {
    r.kind = TxRate::Auto;
  }
  return guarded([&] { return g_dev->sta_transmit(frame, len, r, encrypt) >= 0; }, false);
}

bool khal_sta_add_rx_ba(unsigned tid, uint16_t ssn, uint16_t window) {
  return g_dev && guarded([&] { return g_dev->sta_add_rx_ba(tid, ssn, window); }, false);
}
void khal_sta_leave() { if (g_dev) guarded([] { g_dev->sta_leave(); return true; }, false); }
bool khal_sta_active() { return g_dev && g_dev->sta_active(); }
unsigned khal_sta_tx_acked() { return g_dev ? g_dev->sta_tx_acked() : 0; }
unsigned khal_sta_tx_failed() { return g_dev ? g_dev->sta_tx_failed() : 0; }

int khal_listener_transmit_rate(const uint8_t *frame, size_t len, unsigned kind, unsigned mbps_x2, unsigned mcs,
                                unsigned nss, bool wide80) {
  if (!g_dev) return -1;
  TxRate r;
  r.kind = kind == 1 ? TxRate::Ht : kind == 2 ? TxRate::Vht : kind == 3 ? TxRate::Auto : TxRate::Legacy;
  r.mbps_x2 = mbps_x2 ? mbps_x2 : 12;
  r.mcs = mcs;
  r.nss = nss ? nss : 1;
  r.wide80 = wide80;
  return guarded([&] { return g_dev->transmit_slot(frame, len, r); }, -1);
}
void khal_set_tx_status(KhalTxStatusCallback cb, void *ctx) {
  g_txs = cb;
  g_txs_ctx = ctx;
}
bool khal_add_rx_ba(const uint8_t peer[6], unsigned tid, uint16_t ssn, uint16_t window, uint8_t token) {
  return g_dev && guarded([&] { return g_dev->add_rx_ba(peer, tid, ssn, window, token); }, false);
}
bool khal_remove_rx_ba(unsigned tid) {
  return g_dev && guarded([&] { return g_dev->remove_rx_ba(tid); }, false);
}
uint8_t khal_rx_ba_tids() {
  uint8_t m = 0;
  for (unsigned t = 0; g_dev && t < 8; t++)
    if (g_dev->rx_ba_open(t)) m |= static_cast<uint8_t>(1u << t);
  return m;
}
bool khal_promiscuous() { return g_dev && g_dev->promiscuous(); }
unsigned khal_width() { return g_dev ? g_dev->width_mhz() : 0; }
void khal_tx_stats(KhalTxStats *out) {
  std::memset(out, 0, sizeof(*out));
  if (!g_dev) return;
  const TxStats &s = g_dev->tx_stats();
  out->submitted = s.submitted;
  out->completed = s.completed;
  out->acked = s.acked;
  out->failed = s.failed;
  out->retries = s.retries;
  out->dropped_full = s.dropped_full;
}

bool khal_umac_scan(const uint8_t *channels, size_t count, const uint8_t *ssid, size_t ssid_len, const uint8_t address[6]) {
  return g_dev && guarded([&] { return g_dev->umac_scan(channels, count, ssid, ssid_len, address); }, false);
}
bool khal_scan_running() { return g_dev && g_dev->scan_running(); }
void khal_scan_abort() { if (g_dev) guarded([] { g_dev->scan_abort(); return true; }, false); }
bool khal_sta_set_mfp(bool on) { return g_dev && guarded([&] { return g_dev->sta_set_mfp(on); }, false); }
bool khal_sta_set_igtk(unsigned key_id, const uint8_t key[16], uint64_t rsc) {
  return g_dev && guarded([&] { return g_dev->sta_set_igtk(key_id, key, rsc); }, false);
}
