// SPDX-License-Identifier: GPL-2.0-only
/*
 * User-mode Intel 22000-family driver. Derived from itlwm's hal_iwx
 * (ItlIwx.cpp, GPL-2.0, by zxystd, extended by retropineaple's ForbiddenItlwm),
 * which is itself a port of OpenBSD's if_iwx (ISC, Stefan Sperling et al.),
 * which follows Linux iwlwifi (dual BSD/GPL). Function names keep the iwx_
 * vocabulary where a step corresponds one to one, so the two can be read side
 * by side.
 */
#pragma once
#include "iwx.h"

namespace iwx_detail {
constexpr unsigned kTxPayloadSlot = 4096;
/* Every PNVM section shipped is at most 14 KiB (4 pages). */
constexpr size_t kPnvmPagesMax = 4;
std::string hex(uint32_t value);
std::vector<size_t> pnvm_max_chunks(const uint8_t *data, size_t length, uint32_t mac, uint32_t rf);
} // namespace iwx_detail
