// SPDX-License-Identifier: GPL-2.0-only
#include "mt_station.h"

static int connac_transmit_fixed(Mt7902 &dev, const uint8_t *frame, size_t len, uint16_t rate, bool altx) {
  dev.force_no_ack = -1;
  dev.force_altx = altx ? 1 : -1;
  const int token = dev.transmit(frame, len, rate, Mt7902::kStationOmac);
  dev.force_altx = -1;
  return token;
}

#include "../../radio_common/connac_station.inl"
template class ConnacStation<Mt7902>;
