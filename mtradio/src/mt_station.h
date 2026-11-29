// SPDX-License-Identifier: GPL-2.0-only
#pragma once
#include "mt7902.h"
#include "../../radio_common/connac_station.h"

using MtStation = ConnacStation<Mt7902>;
extern template class ConnacStation<Mt7902>;
