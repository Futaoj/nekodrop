/* SPDX-License-Identifier: MIT */
#pragma once

#include <stddef.h>
#include <stdint.h>

static inline int neko_mmio_fits(size_t bar_length, uint32_t offset, uint32_t width)
{
    return (width == 1 || width == 2 || width == 4) && !(offset & (width - 1)) &&
           offset <= bar_length && width <= bar_length - offset;
}
