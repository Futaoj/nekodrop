// SPDX-License-Identifier: GPL-2.0-only
#include "mtk_station.h"

static int connac_transmit_fixed(mtk::MtkDevice &dev, const uint8_t *frame, size_t len, uint16_t rate, bool altx) {
  return dev.transmit_raw(frame, len, rate, mtk::MtkDevice::kStationOmac, false, altx);
}

#include "../../radio_common/connac_station.inl"
template class ConnacStation<mtk::MtkDevice>;
