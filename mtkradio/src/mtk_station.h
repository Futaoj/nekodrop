// SPDX-License-Identifier: GPL-2.0-only
#pragma once
#include "mtk_dev.h"
#include "../../radio_common/connac_station.h"

using MtkStation = ConnacStation<mtk::MtkDevice>;
extern template class ConnacStation<mtk::MtkDevice>;
