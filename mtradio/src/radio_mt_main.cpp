// SPDX-License-Identifier: GPL-2.0-only
/* nekodrop-radio-mt: owns a MediaTek MT7902 through the register proxy and
 * relays frames for one client (awdld) over winawdl's radio pipe
 * (radio_link.h), like nekodrop-radio-rtl does for the RTL8852CE.
 *
 * Usage: nekodrop-radio-mt <channel> [--width 20|40|80] [--country CC]
 *        [--fw-dir DIR] [--data-rate auto|MCSn|OFDMn] [--sta-config FILE]
 *        [--run-for SECONDS]
 *        nekodrop-radio-mt <channel> --test-rx SECONDS   (no pipe: what is heard)
 *        nekodrop-radio-mt <channel> --test-tx SECONDS   (probes an access point heard)
 *        nekodrop-radio-mt <channel> --test-switch N     (times N channel moves)
 *
 * With --sta-config the radio also runs a Wi-Fi station (Concurrent mode):
 * iwxradio's WifiStation through MtStation (mt_station.h). The card has one
 * channel at a time, so when the access point is on another channel than
 * AWDL the radio moves between the two in step with AWDL's 16-entry channel
 * sequence, naming the router's channel in the entries it spends there (the
 * coexistence plan of iwxradio's coex_plan.h). stdin takes "scan [SSID hex]"
 * and "rejoin" from the service, as the Intel radio's.
 *
 * One thread owns the card: it drains the RX rings and the client's queue.
 * Another reads the pipe. Lines starting "radio: " are for NekoDropService
 * (Supervisor.OnRadioLine): "ready on channel", "bring-up failed: ", "rx: ",
 * "event: ". */
#include "radio_mt_runtime.h"
#include "mt7902.h"
#include <cstdio>

using namespace mt_radio;

int main(int argc, char **argv) {
  const auto opt = parse(argc, argv);
  if (!opt) {
    std::fprintf(stderr,
                 "usage: %s <channel> [--width 20|40|80] [--country CC] [--fw-dir DIR] "
                 "[--data-rate auto|MCSn|OFDMn] [--test-rx S] [--test-tx S]\n",
                 argv[0]);
    return 2;
  }
  Mt7902 dev;
  if (!open_monitor(dev, *opt)) return 1;
  const int rc = has_probe(*opt) ? run_probe(dev, *opt) : run_relay(dev, *opt);
  dev.close();
  return g_card_dead ? 3 : rc;
}
