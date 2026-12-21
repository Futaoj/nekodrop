// SPDX-License-Identifier: GPL-2.0-only
#include "awdl_peer_table.h"
#include "awdl_policy.h"
#include "mtk_caps.h"

#include <array>
#include <cassert>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <deque>
#include <vector>

namespace {

std::vector<uint8_t> make_awdl_action_frame(const uint8_t src[6], uint16_t aw_counter,
                                            uint16_t down_tu, const uint8_t chseq[16]) {
  std::vector<uint8_t> f(40, 0);
  f[0] = 0xd0u;
  static constexpr uint8_t kAwdlBssid[6] = {0x00, 0x25, 0x00, 0xff, 0x94, 0x73};
  std::memcpy(f.data() + 4, kAwdlBssid, 6);
  std::memcpy(f.data() + 10, src, 6);
  std::memcpy(f.data() + 16, kAwdlBssid, 6);
  f[24] = 0x7fu;
  f[25] = 0x00u;
  f[26] = 0x17u;
  f[27] = 0xf2u;
  f[28] = 0x08u;

  /* TLV 4 (Synchronization Parameters, 31 bytes). */
  f.push_back(4u);
  f.push_back(31u);
  f.push_back(0u);
  const size_t tlv4 = f.size();
  f.resize(tlv4 + 31u, 0);
  f[tlv4 + 1] = static_cast<uint8_t>(down_tu & 0xffu);
  f[tlv4 + 2] = static_cast<uint8_t>(down_tu >> 8);
  f[tlv4 + 5] = 16u; /* awPeriodTU = 16 */
  f[tlv4 + 27] = 4u; /* presence_mode = 4 */
  f[tlv4 + 29] = static_cast<uint8_t>(aw_counter & 0xffu);
  f[tlv4 + 30] = static_cast<uint8_t>(aw_counter >> 8);

  /* TLV 18 (Channel Sequence, 6 + 32 = 38 bytes, encoding=1 legacy). */
  f.push_back(18u);
  f.push_back(38u);
  f.push_back(0u);
  f.push_back(15u);   /* count - 1 */
  f.push_back(1u);    /* encoding = 1 (legacy: flags, ch) */
  f.push_back(0u);    /* duplicate_count */
  f.push_back(3u);    /* step_count */
  f.push_back(0xffu); /* fill */
  f.push_back(0xffu);
  for (int i = 0; i < 16; ++i) {
    f.push_back(0x00u);
    f.push_back(chseq[i]);
  }
  return f;
}

struct TestQueuedTx {
  std::vector<uint8_t> frame;
  uint8_t tag = 0;
};

std::vector<uint8_t> make_addba_rsp_frame(const uint8_t peer[6], uint8_t tid, uint8_t token) {
  std::vector<uint8_t> f(33, 0);
  f[0] = 0xd0u;
  std::memcpy(f.data() + 4, peer, 6);
  f[24] = 3u;
  f[25] = 1u;
  f[26] = token;
  const uint16_t params = static_cast<uint16_t>(2u | (static_cast<uint16_t>(tid) << 2) | (64u << 6));
  f[29] = static_cast<uint8_t>(params & 0xffu);
  f[30] = static_cast<uint8_t>(params >> 8);
  return f;
}

std::vector<uint8_t> make_data_frame(const uint8_t peer[6], uint16_t seq) {
  std::vector<uint8_t> f(64, 0);
  f[0] = 0x88u;
  std::memcpy(f.data() + 4, peer, 6);
  f[22] = static_cast<uint8_t>((seq << 4) & 0xf0u);
  f[23] = static_cast<uint8_t>((seq >> 4) & 0xffu);
  return f;
}

void test_multipeer_isolation_and_eviction() {
  const uint8_t iphone[6] = {0x4e, 0xa6, 0x2c, 0x07, 0x85, 0x30};
  const uint8_t neighbor[6] = {0x42, 0x8a, 0xbc, 0x79, 0xa9, 0x4d};
  const uint8_t seq_iphone[16] = {149, 149, 149, 0, 0, 0, 0, 0, 6, 0, 0, 0, 149, 149, 0, 0};
  const uint8_t seq_neighbor[16] = {149, 0, 0, 0, 0, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0};

  awdl_tx::AwdlPeerTable table;
  const uint64_t t0 = 10000000ULL;

  auto act_i = make_awdl_action_frame(iphone, 0, 16, seq_iphone);
  auto act_n = make_awdl_action_frame(neighbor, 0, 16, seq_neighbor);

  assert(table.note_action(iphone, act_i.data(), act_i.size(), t0, 149, -43) != nullptr);
  table.note_unicast_rx(iphone, t0 + 1000, -43);

  /* Neighbor sends AWDL Action: must NOT hijack iPhone's schedule, RX activity, seq, or backoff. */
  assert(table.note_action(neighbor, act_n.data(), act_n.size(), t0 + 5000, 149, -85) != nullptr);
  assert(table.active_count() == 2);
  assert(table.has_known_schedule(iphone, t0 + 10000));
  assert(table.has_known_schedule(neighbor, t0 + 10000));
  assert(table.any_fresh(t0 + 10000));
  assert(table.peer_recently_replied(iphone, t0 + 10000));
  assert(!table.peer_recently_replied(neighbor, t0 + 10000));

  /* Per-peer QoS sequence numbers are completely independent. */
  assert(table.peek_next_qos_seq(iphone) == 1);
  table.commit_qos_seq(iphone, 1, t0 + 10000);
  assert(table.peek_next_qos_seq(iphone) == 2);
  assert(table.peek_next_qos_seq(neighbor) == 1);

  /* Per-peer TX ADDBA exponential backoff (0 -> 2 -> 8 -> 30 s) and reset on enable. */
  assert(table.can_send_tx_addba(iphone, t0 + 20000));
  table.note_tx_addba_sent(iphone, t0 + 20000);
  assert(!table.can_send_tx_addba(iphone, t0 + 20000 + 1900000ULL));
  assert(table.can_send_tx_addba(iphone, t0 + 20000 + 2000000ULL));
  assert(table.can_send_tx_addba(neighbor, t0 + 20000 + 100000ULL)); /* independent */
  table.note_tx_addba_sent(iphone, t0 + 2020000ULL);
  assert(!table.can_send_tx_addba(iphone, t0 + 2020000ULL + 7900000ULL));
  assert(table.can_send_tx_addba(iphone, t0 + 2020000ULL + 8000000ULL));
  table.note_tx_addba_sent(iphone, t0 + 10020000ULL);
  assert(!table.can_send_tx_addba(iphone, t0 + 10020000ULL + 29000000ULL));
  assert(table.can_send_tx_addba(iphone, t0 + 10020000ULL + 30000000ULL));
  table.note_tx_ba_enabled(iphone);
  assert(table.can_send_tx_addba(iphone, t0 + 10020001ULL));

  /* Full-table eviction prefers weak inactive neighbors over active close iPhone. */
  for (uint8_t k = 0; k < 7; ++k) {
    const uint8_t weak[6] = {0x42, 0x8a, 0xbc, 0x00, 0x00, static_cast<uint8_t>(k + 1)};
    auto act_w = make_awdl_action_frame(weak, 0, 16, seq_neighbor);
    table.note_action(weak, act_w.data(), act_w.size(), t0 + 20000 + k * 1000ULL, 149,
                      static_cast<int8_t>(-80 - k));
  }
  assert(table.active_count() == awdl_tx::AwdlPeerTable::kMaxPeers);
  assert(table.find(iphone) != nullptr); /* active -43 dBm iPhone survived eviction */

  /* Local MAC change keeps peer schedule/RSSI but resets session-scoped RX/seq/ADDBA state. */
  table.on_local_mac_changed();
  assert(table.find(iphone) != nullptr);
  assert(table.has_known_schedule(iphone, t0 + 50000));
  assert(!table.peer_recently_replied(iphone, t0 + 50000));
  assert(table.current_qos_seq(iphone) == 0);
}

void test_addba_response_front_dedup_and_full_eviction() {
  const uint8_t peer_a[6] = {0x4e, 0xa6, 0x2c, 0x07, 0x85, 0x30};
  const uint8_t peer_b[6] = {0x62, 0x11, 0x22, 0x33, 0x44, 0x55};
  std::deque<TestQueuedTx> q;

  /* Fill with 3 Data frames (queue max = 4). */
  q.push_back({make_data_frame(peer_a, 1), 1});
  q.push_back({make_data_frame(peer_a, 2), 2});
  q.push_back({make_data_frame(peer_b, 3), 3});

  /* Enqueue ADDBA_RSP(peer_a, tid=0, tok=10) -> goes to front ahead of Data. */
  awdl_tx::enqueue_addba_response_dedup(q, 4, {make_addba_rsp_frame(peer_a, 0, 10), 10});
  assert(q.size() == 4);
  assert(q[0].tag == 10);

  /* Queue is now full (4/4). Enqueue ADDBA_RSP(peer_b, tid=0, tok=20) -> evicts back Data frame,
   * stays behind peer_a's ADDBA_RSP (FIFO among ADDBA_RSPs) and ahead of Data. */
  awdl_tx::enqueue_addba_response_dedup(q, 4, {make_addba_rsp_frame(peer_b, 0, 20), 20});
  assert(q.size() == 4);
  assert(q[0].tag == 10);
  assert(q[1].tag == 20);
  assert(q[2].tag == 1);
  assert(q[3].tag == 2);

  /* Newer token for same (peer_a, tid=0, tok=11) replaces stale tok=10 without disturbing peer_b. */
  awdl_tx::enqueue_addba_response_dedup(q, 4, {make_addba_rsp_frame(peer_a, 0, 11), 11});
  assert(q.size() == 4);
  assert(q[0].tag == 20);
  assert(q[1].tag == 11);
  assert(q[2].tag == 1);
  assert(q[3].tag == 2);
}

void test_rx_stall_tracker_busy_vs_quiet_and_awdl_isolation() {
  using Action = awdl_tx::RxStallTracker::Action;

  /* 1. Quiet channel with heavy AWDL-only traffic (ambient_rx == 0):
   *    must NOT classify as busy; stays on conservative 10 s + 8 s thresholds. */
  awdl_tx::RxStallTracker quiet;
  uint64_t t = 1000000ULL;
  quiet.reset_baseline(t, 0, 0);
  uint64_t live = 0;
  for (int i = 0; i < 12; ++i) {
    t += 1000000ULL;
    live += 50;
    assert(quiet.poll(t, live, 0) == Action::None);
  }
  assert(!quiet.is_busy_channel());
  assert(quiet.poll(t + 3000000ULL, live, 0) == Action::None);
  assert(quiet.poll(t + 9999999ULL, live, 0) == Action::None);
  assert(quiet.poll(t + 10000000ULL, live, 0) == Action::Stage1Check);
  assert(quiet.poll(t + 17999999ULL, live, 0) == Action::None);
  assert(quiet.poll(t + 18000000ULL, live, 0) == Action::Stage2Reset);
  quiet.note_stage2_done(t + 18000000ULL, live, 0);
  assert(quiet.recovered_latched());
  /* Single-shot latch: does NOT reset again while RX remains 0. */
  assert(quiet.poll(t + 100000000ULL, live, 0) == Action::None);

  /* 2. Busy channel (>= 25 non-AWDL ambient frames across 2 consecutive 5 s buckets):
   *    triggers Stage 1 at 3 s and Stage 2 at +2 s (even right after bucket rollover). */
  awdl_tx::RxStallTracker busy;
  t = 1000000ULL;
  busy.reset_baseline(t, 0, 0);
  uint64_t amb = 0;
  live = 0;
  /* Bucket 1 (t=1s..6s): 40 ambient frames */
  t += 1000000ULL;
  amb += 40;
  live += 60;
  assert(busy.poll(t, live, amb) == Action::None);
  /* Bucket 2 (t=7s..12s): 40 ambient frames */
  t += 5500000ULL;
  amb += 40;
  live += 60;
  assert(busy.poll(t, live, amb) == Action::None);
  assert(busy.is_busy_channel());
  /* Bucket 3 rollover with just 1 ambient frame right before hardware RX lockup! */
  t += 5100000ULL;
  amb += 1;
  live += 1;
  assert(busy.poll(t, live, amb) == Action::None);
  assert(busy.is_busy_channel()); /* preserved via _bucket_prev2 + _bucket_prev + fresh _last_ambient_us */
  /* Stall starts now: Stage 1 at 3 s, Stage 2 at +2 s. */
  assert(busy.poll(t + 2999999ULL, live, amb) == Action::None);
  assert(busy.poll(t + 3000000ULL, live, amb) == Action::Stage1Check);
  assert(busy.poll(t + 4999999ULL, live, amb) == Action::None);
  assert(busy.poll(t + 5000000ULL, live, amb) == Action::Stage2Reset);
  busy.note_stage2_done(t + 5000000ULL, live, amb);

  /* Once RX resumes, latch clears, but 60 s hard-reset cooldown still applies. */
  const uint64_t t_res = t + 6000000ULL;
  live += 5;
  amb += 5;
  assert(busy.poll(t_res, live, amb) == Action::None);
  assert(!busy.recovered_latched());
}

void test_plain_data_goes_out_as_apple_qos_data() {
  /* awdld's plain Data: sequence 0x015, LLC/SNAP + AWDL header + payload. */
  std::vector<uint8_t> plain(24 + 16, 0);
  plain[0] = 0x08u;
  const uint8_t peer[6] = {0x42, 0x11, 0x22, 0x33, 0x44, 0x55};
  std::memcpy(plain.data() + 4, peer, 6);
  plain[22] = 0x50u;
  plain[23] = 0x01u;
  for (size_t i = 24; i < plain.size(); ++i) plain[i] = static_cast<uint8_t>(i);
  std::vector<uint8_t> out;

  /* Unicast: TID 0 on the per-peer sequence, body unchanged. */
  assert(awdl::build_apple_qos_data(plain.data(), plain.size(), 0x123, out) == plain.size() + 2);
  assert(out[0] == 0x88u && out[1] == 0x00u);
  assert(((out[22] | (out[23] << 8)) >> 4) == 0x123);
  assert(out[24] == 0x00u && out[25] == 0x00u);
  assert(std::memcmp(out.data() + 26, plain.data() + 24, plain.size() - 24) == 0);

  /* Multicast (33:33:00:00:00:fb, mDNS): TID 6, awdld's sequence kept. */
  const uint8_t mdns[6] = {0x33, 0x33, 0x00, 0x00, 0x00, 0xfb};
  std::memcpy(plain.data() + 4, mdns, 6);
  assert(awdl::build_apple_qos_data(plain.data(), plain.size(), 0x123, out) == plain.size() + 2);
  assert(out[0] == 0x88u && out[24] == 0x06u && out[25] == 0x00u);
  assert(((out[22] | (out[23] << 8)) >> 4) == 0x015);
  assert(std::memcmp(out.data() + 4, mdns, 6) == 0);

  /* Already QoS Data, or too short: left alone. */
  plain[0] = 0x88u;
  assert(awdl::build_apple_qos_data(plain.data(), plain.size(), 0x123, out) == 0);
  assert(awdl::build_apple_qos_data(plain.data(), 20, 0x123, out) == 0);
}

void test_chip_capabilities() {
  /* MT7922 (0x7922) */
  assert(mtk::chip_uses_infra_tx_ba(0x7922u));
  assert(mtk::chip_uses_split_rx_amsdu(0x7922u));
  assert(mtk::chip_uses_rx_stall_recovery(0x7922u));
  assert(!mtk::chip_uses_he_basic_bss(0x7922u));
  assert(!mtk::chip_uses_64k_ht_ampdu(0x7922u));
  assert(!mtk::chip_uses_long_tx_amsdu(0x7922u));
  assert(!mtk::chip_uses_late_rx_delivery(0x7922u));
  assert(mtk::chip_uses_scan_scoped_sniffer(0x7922u));

  /* MT7920 (0x7920) */
  assert(mtk::chip_uses_infra_tx_ba(0x7920u));
  assert(!mtk::chip_uses_split_rx_amsdu(0x7920u));
  assert(!mtk::chip_uses_rx_stall_recovery(0x7920u));
  assert(!mtk::chip_uses_he_basic_bss(0x7920u));
  assert(!mtk::chip_uses_64k_ht_ampdu(0x7920u));
  assert(!mtk::chip_uses_long_tx_amsdu(0x7920u));
  assert(!mtk::chip_uses_late_rx_delivery(0x7920u));
  assert(!mtk::chip_uses_scan_scoped_sniffer(0x7920u));

  /* MT7921 / RZ608 (0x7961) */
  assert(mtk::chip_uses_infra_tx_ba(0x7961u));
  assert(mtk::chip_uses_split_rx_amsdu(0x7961u));
  assert(mtk::chip_uses_rx_stall_recovery(0x7961u));
  assert(mtk::chip_uses_he_basic_bss(0x7961u));
  assert(mtk::chip_uses_64k_ht_ampdu(0x7961u));
  assert(mtk::chip_uses_long_tx_amsdu(0x7961u));
  assert(mtk::chip_uses_late_rx_delivery(0x7961u));
  assert(!mtk::chip_uses_scan_scoped_sniffer(0x7961u));

  /* Unknown / non-Connac2 chip IDs */
  for (uint32_t id : {0x0000u, 0x7925u}) {
    assert(!mtk::chip_uses_infra_tx_ba(id));
    assert(!mtk::chip_uses_split_rx_amsdu(id));
    assert(!mtk::chip_uses_rx_stall_recovery(id));
    assert(!mtk::chip_uses_he_basic_bss(id));
    assert(!mtk::chip_uses_64k_ht_ampdu(id));
    assert(!mtk::chip_uses_long_tx_amsdu(id));
    assert(!mtk::chip_uses_late_rx_delivery(id));
    assert(!mtk::chip_uses_scan_scoped_sniffer(id));
  }
}

void test_qos_ctrl_offset() {
  assert(mtk::qos_ctrl_offset(0x0088u) == 24u);
  assert(mtk::qos_ctrl_offset(0x0188u) == 24u);
  assert(mtk::qos_ctrl_offset(0x0288u) == 24u);
  assert(mtk::qos_ctrl_offset(0x0388u) == 30u);
}

std::vector<uint8_t> make_test_data(uint8_t fc0, const uint8_t da[6], const uint8_t sa[6],
                                    size_t payload_len, uint8_t fill) {
  const size_t hlen = ((fc0 & 0x80u) != 0u) ? 26u : 24u;
  std::vector<uint8_t> f(hlen + payload_len, 0u);
  f[0] = fc0;
  std::memcpy(f.data() + 4, da, 6);
  std::memcpy(f.data() + 10, sa, 6);
  for (size_t i = 0; i < payload_len; ++i) {
    f[hlen + i] = static_cast<uint8_t>(fill + i);
  }
  return f;
}

void test_coalesce_tx_amsdu_pair() {
  const uint8_t da[6] = {0x4e, 0xa6, 0x2c, 0x07, 0x85, 0x30};
  const uint8_t other_da[6] = {0x62, 0x11, 0x22, 0x33, 0x44, 0x55};
  const uint8_t mcast_da[6] = {0x33, 0x33, 0x00, 0x00, 0x00, 0xfb};
  const uint8_t sa[6] = {0x30, 0x03, 0xc8, 0xcb, 0xcc, 0x31};
  const uint8_t other_sa[6] = {0xaa, 0xbb, 0xcc, 0xdd, 0xee, 0xff};
  std::vector<uint8_t> out;

  /* Reject small frames (< 800 B payload, e.g. TCP ACK). */
  auto small = make_test_data(0x08u, da, sa, 60u, 1u);
  auto big1 = make_test_data(0x08u, da, sa, 1400u, 0x10u);
  auto big2 = make_test_data(0x08u, da, sa, 1400u, 0x80u);
  assert(!mtk::coalesce_tx_amsdu_pair(small.data(), small.size(), big2.data(), big2.size(), 5u, out));
  assert(!mtk::coalesce_tx_amsdu_pair(big1.data(), big1.size(), small.data(), small.size(), 5u, out));

  /* Reject mismatched DA/SA, multicast DA, non-Data frame, and total > 3839 B. */
  auto bad_da = make_test_data(0x08u, other_da, sa, 1000u, 1u);
  auto bad_sa = make_test_data(0x08u, da, other_sa, 1000u, 1u);
  auto mc = make_test_data(0x08u, mcast_da, sa, 1000u, 1u);
  auto mgmt = make_test_data(0xd0u, da, sa, 1000u, 1u);
  auto huge1 = make_test_data(0x08u, da, sa, 1900u, 1u);
  auto huge2 = make_test_data(0x08u, da, sa, 1900u, 2u);
  assert(!mtk::coalesce_tx_amsdu_pair(big1.data(), big1.size(), bad_da.data(), bad_da.size(), 5u, out));
  assert(!mtk::coalesce_tx_amsdu_pair(big1.data(), big1.size(), bad_sa.data(), bad_sa.size(), 5u, out));
  assert(!mtk::coalesce_tx_amsdu_pair(mc.data(), mc.size(), mc.data(), mc.size(), 5u, out));
  assert(!mtk::coalesce_tx_amsdu_pair(mgmt.data(), mgmt.size(), big2.data(), big2.size(), 5u, out));
  assert(!mtk::coalesce_tx_amsdu_pair(huge1.data(), huge1.size(), huge2.data(), huge2.size(), 5u, out));

  /* Coalesce two 1400 B plain Data frames cleanly. */
  assert(mtk::coalesce_tx_amsdu_pair(big1.data(), big1.size(), big2.data(), big2.size(), 0x2a5u, out));
  const size_t expected_1400 = 26u + (14u + 1400u) + 2u + (14u + 1400u);
  assert(out.size() == expected_1400);
  assert(out[0] == 0x88u);
  assert(((out[22] | (out[23] << 8)) >> 4) == 0x2a5u);
  assert(out[24] == 0x80u && out[25] == 0x00u);
  assert(std::memcmp(out.data() + 26, da, 6) == 0);
  assert(std::memcmp(out.data() + 32, sa, 6) == 0);
  assert(out[38] == static_cast<uint8_t>(1400u >> 8) && out[39] == static_cast<uint8_t>(1400u & 0xffu));
  assert(std::memcmp(out.data() + 40, big1.data() + 24, 1400u) == 0);
  assert(out[1440] == 0u && out[1441] == 0u);
  const size_t sf2 = 1442u;
  assert(std::memcmp(out.data() + sf2, da, 6) == 0);
  assert(std::memcmp(out.data() + sf2 + 6, sa, 6) == 0);
  assert(out[sf2 + 12] == static_cast<uint8_t>(1400u >> 8) && out[sf2 + 13] == static_cast<uint8_t>(1400u & 0xffu));
  assert(std::memcmp(out.data() + sf2 + 14, big2.data() + 24, 1400u) == 0);

  /* Non-4-byte-aligned payload (801 B): sub1 = 815 B -> 1-byte zero pad, no trailing pad. */
  auto odd1 = make_test_data(0x08u, da, sa, 801u, 0x20u);
  auto odd2 = make_test_data(0x08u, da, sa, 803u, 0x40u);
  assert(mtk::coalesce_tx_amsdu_pair(odd1.data(), odd1.size(), odd2.data(), odd2.size(), 0x007u, out));
  assert(out.size() == 26u + (14u + 801u) + 1u + (14u + 803u));
  assert(out[26u + 14u + 801u] == 0u);
  const size_t odd_sf2 = 26u + 14u + 801u + 1u;
  assert(out[odd_sf2 + 12] == static_cast<uint8_t>(803u >> 8) &&
         out[odd_sf2 + 13] == static_cast<uint8_t>(803u & 0xffu));
  assert(std::memcmp(out.data() + odd_sf2 + 14, odd2.data() + 24, 803u) == 0);

  /* Coalesce two QoS Data frames (fc0=0x88, h1=h2=26). */
  auto q1 = make_test_data(0x88u, da, sa, 1000u, 0x33u);
  auto q2 = make_test_data(0x88u, da, sa, 1000u, 0x77u);
  assert(mtk::coalesce_tx_amsdu_pair(q1.data(), q1.size(), q2.data(), q2.size(), 0x123u, out));
  assert(out.size() == 26u + (14u + 1000u) + 2u + (14u + 1000u));
  assert(out[0] == 0x88u && out[24] == 0x80u && out[25] == 0x00u);
  assert(std::memcmp(out.data() + 40, q1.data() + 26, 1000u) == 0);
  assert(std::memcmp(out.data() + 26 + 1014 + 2 + 14, q2.data() + 26, 1000u) == 0);
}

void test_append_tx_amsdu_up_to_the_peer_mpdu() {
  const uint8_t da[6] = {0x4e, 0xa6, 0x2c, 0x07, 0x85, 0x30};
  const uint8_t other_da[6] = {0x62, 0x11, 0x22, 0x33, 0x44, 0x55};
  const uint8_t sa[6] = {0x30, 0x03, 0xc8, 0xcb, 0xcc, 0x31};
  std::vector<std::vector<uint8_t>> f;
  for (uint8_t i = 0; i < 6; ++i) f.push_back(make_test_data(0x08u, da, sa, 1501u + i, i));
  std::vector<uint8_t> out;
  assert(mtk::coalesce_tx_amsdu_pair(f[0].data(), f[0].size(), f[1].data(), f[1].size(), 9u, out));

  /* Another receiver and a small frame stay out, and leave the A-MSDU as it was. */
  const std::vector<uint8_t> pair = out;
  auto other = make_test_data(0x08u, other_da, sa, 1500u, 1u);
  auto small = make_test_data(0x08u, da, sa, 60u, 1u);
  assert(!mtk::append_tx_amsdu(other.data(), other.size(), mtk::kLongAmsduBytes, out));
  assert(!mtk::append_tx_amsdu(small.data(), small.size(), mtk::kLongAmsduBytes, out));
  assert(out == pair);

  /* Five 1500-byte packets fit in 7987 bytes, a sixth does not. */
  for (size_t i = 2; i < 5; ++i) {
    assert(mtk::append_tx_amsdu(f[i].data(), f[i].size(), mtk::kLongAmsduBytes, out));
  }
  assert(!mtk::append_tx_amsdu(f[5].data(), f[5].size(), mtk::kLongAmsduBytes, out));
  size_t off = 26, n = 0;
  for (; off < out.size(); ++n) {
    const size_t sub = (size_t(out[off + 12]) << 8) | out[off + 13];
    assert(sub == f[n].size() - 24 && std::memcmp(out.data() + off + 14, f[n].data() + 24, sub) == 0);
    off += 14 + sub;
    if (off < out.size()) off = 26 + ((off - 26 + 3) & ~size_t(3));
  }
  assert(n == 5 && off == out.size() && out.size() <= mtk::kLongAmsduBytes);
}

void test_peer_max_mpdu_from_vht_capabilities() {
  const uint8_t peer[6] = {0x4e, 0xa6, 0x2c, 0x07, 0x85, 0x30};
  uint8_t chseq[16];
  std::memset(chseq, 44, sizeof(chseq));
  std::vector<uint8_t> f = make_awdl_action_frame(peer, 1, 8, chseq);
  awdl_tx::AwdlPeerTable peers;
  peers.note_action(peer, f.data(), f.size(), 1000, 44, -40);
  assert(peers.max_mpdu(peer) == 0);

  const uint8_t vht[] = {17, 14, 0, 191, 12, 0x32, 0x01, 0x80, 0x03, 0xfa, 0xff, 0, 0, 0xfa, 0xff, 0, 0};
  f.insert(f.end(), std::begin(vht), std::end(vht));
  assert(mtk::awdl_peer_max_mpdu(f.data(), f.size()) == 11454);
  assert(mtk::awdl_peer_max_mpdu(f.data(), f.size() - 1) == 0); /* truncated */
  peers.note_action(peer, f.data(), f.size(), 2000, 44, -40);
  assert(peers.max_mpdu(peer) == 11454);

  /* Another element first, and one that runs past the TLV. */
  const size_t tlv = f.size() - sizeof(vht);
  const uint8_t ht[] = {45, 3, 0xef, 0x01, 0x17};
  f.insert(f.begin() + static_cast<ptrdiff_t>(tlv + 3), std::begin(ht), std::end(ht));
  f[tlv + 1] = 19;
  assert(mtk::awdl_peer_max_mpdu(f.data(), f.size()) == 11454);
  f[tlv + 4] = 18;
  assert(mtk::awdl_peer_max_mpdu(f.data(), f.size()) == 0);
}

/* A long A-MSDU queued before the Block Ack session ended goes; what is behind it stays. */
void test_long_amsdu_dropped_after_its_session() {
  std::deque<std::vector<uint8_t>> q;
  q.emplace_back(mtk::kLongAmsduBytes);
  q.emplace_back(mtk::kPairAmsduBytes);
  q.emplace_back(1526);
  const auto drain = [&q](bool tx_ba_active) {
    std::erase_if(q, [&](const auto &f) { return mtk::long_amsdu_stranded(f.size(), tx_ba_active); });
    return q.size();
  };
  assert(drain(true) == 3);
  assert(drain(false) == 2 && q.front().size() == mtk::kPairAmsduBytes);
}

void test_long_amsdus_pause_when_many_are_lost() {
  mtk::LongAmsduGuard g;
  /* A few at every channel move do not count, nor one in four. */
  for (int i = 0; i < 100; i++) {
    for (unsigned k = 0; k < 200; k++) g.note(k >= 8, 1000);
  }
  for (int i = 0; i < 1000; i++) g.note(i % 4 != 0, 1000);
  assert(g.allows(1000));
  for (unsigned k = 0; k < 16; k++) g.note(false, 2000);
  assert(!g.allows(2000) && !g.allows(6999) && g.allows(7000));
  g.note(false, 7000);
  assert(g.allows(7000)); /* counts from zero again */
  /* Every second one gets through. */
  for (int i = 0; i < 64; i++) g.note(i % 2 != 0, 8000);
  assert(!g.allows(8000));
}

} // namespace

int main() {
  test_multipeer_isolation_and_eviction();
  test_addba_response_front_dedup_and_full_eviction();
  test_rx_stall_tracker_busy_vs_quiet_and_awdl_isolation();
  test_plain_data_goes_out_as_apple_qos_data();
  test_chip_capabilities();
  test_qos_ctrl_offset();
  test_coalesce_tx_amsdu_pair();
  test_append_tx_amsdu_up_to_the_peer_mpdu();
  test_peer_max_mpdu_from_vht_capabilities();
  test_long_amsdu_dropped_after_its_session();
  test_long_amsdus_pause_when_many_are_lost();
  std::puts("mtk_awdl_test: all tests passed");
  return 0;
}
