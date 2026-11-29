/* SPDX-License-Identifier: GPL-2.0-only */
#include "../mmio_bounds.h"
#include <stdio.h>

#define CHECK(condition) do { if (!(condition)) { \
    fprintf(stderr, "%s:%d: %s\n", __FILE__, __LINE__, #condition); return 1; \
} } while (0)

int main(void)
{
    CHECK(neko_mmio_fits(16, 12, 4));
    CHECK(neko_mmio_fits(16, 14, 2));
    CHECK(neko_mmio_fits(16, 15, 1));
    CHECK(!neko_mmio_fits(16, 16, 1));
    CHECK(!neko_mmio_fits(15, 12, 4));
    CHECK(!neko_mmio_fits(16, 2, 4));
    CHECK(!neko_mmio_fits(16, 1, 2));
    CHECK(!neko_mmio_fits(16, 0, 0));
    CHECK(!neko_mmio_fits(16, 0, 3));
    CHECK(!neko_mmio_fits(16, 0, 8));
    CHECK(!neko_mmio_fits(0, 0, 1));
    CHECK(!neko_mmio_fits(16, UINT32_MAX - 3, 4));
    CHECK(!neko_mmio_fits(UINT32_MAX, UINT32_MAX - 3, 4));
    CHECK(!neko_mmio_fits(UINT32_MAX, UINT32_MAX, 1));
    return 0;
}
