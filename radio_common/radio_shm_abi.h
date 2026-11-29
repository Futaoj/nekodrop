/* SPDX-License-Identifier: MIT */
/* Windows radio IPC v1, shared by the C producer/consumer and C++ radio. */
#pragma once
#include <stddef.h>
#include <stdint.h>
#include <windows.h>

#define RADIO_SHM_MAGIC 0x4E4B5348u /* "NKSH" */
#define RADIO_SHM_VERSION 1u
#define RADIO_SHM_RING_SIZE (4u * 1024u * 1024u) /* 4 MiB power-of-2 */
#define RADIO_SHM_RING_MASK (RADIO_SHM_RING_SIZE - 1u)

#define RADIO_LINK_CAP_SHM_GLOBAL 1u /* radio_link_hello.reserved[0] bit 0 */
#define RADIO_LINK_CAP_SHM_LOCAL 2u  /* radio_link_hello.reserved[0] bit 1 */

#define RADIO_SHM_MAP_GLOBAL "Global\\nekodrop-radio-shm-v1"
#define RADIO_SHM_RX_GLOBAL "Global\\nekodrop-radio-shm-rx-v1"
#define RADIO_SHM_TX_GLOBAL "Global\\nekodrop-radio-shm-tx-v1"

#define RADIO_SHM_MAP_LOCAL "Local\\nekodrop-radio-shm-v1"
#define RADIO_SHM_RX_LOCAL "Local\\nekodrop-radio-shm-rx-v1"
#define RADIO_SHM_TX_LOCAL "Local\\nekodrop-radio-shm-tx-v1"

typedef struct radio_shm_ring {
  volatile LONG write_pos;
  volatile LONG pad0[15];
  volatile LONG read_pos;
  volatile LONG waiting;
  volatile LONG pad1[14];
  uint8_t data[RADIO_SHM_RING_SIZE];
} RadioShmRing;

typedef struct radio_shm_layout {
  uint32_t magic;
  uint32_t version;
  volatile LONG epoch;
  volatile LONG client_ready; /* set to 1 by awdld once mapping + events are open */
  uint32_t reserved[12];
  RadioShmRing rx; /* radio -> awdld */
  RadioShmRing tx; /* awdld -> radio */
} RadioShmLayout;

#ifdef __cplusplus
#define RADIO_SHM_ASSERT static_assert
#else
#define RADIO_SHM_ASSERT _Static_assert
#endif
RADIO_SHM_ASSERT(sizeof(LONG) == 4, "SHM atomic width");
RADIO_SHM_ASSERT(offsetof(RadioShmRing, write_pos) == 0, "SHM writer offset");
RADIO_SHM_ASSERT(offsetof(RadioShmRing, read_pos) == 64, "SHM reader offset");
RADIO_SHM_ASSERT(offsetof(RadioShmRing, waiting) == 68, "SHM waiting offset");
RADIO_SHM_ASSERT(offsetof(RadioShmRing, data) == 128, "SHM payload offset");
RADIO_SHM_ASSERT(sizeof(RadioShmRing) == 128u + RADIO_SHM_RING_SIZE, "SHM ring size");
RADIO_SHM_ASSERT(offsetof(RadioShmLayout, epoch) == 8, "SHM epoch offset");
RADIO_SHM_ASSERT(offsetof(RadioShmLayout, client_ready) == 12, "SHM client-ready offset");
RADIO_SHM_ASSERT(offsetof(RadioShmLayout, rx) == 64, "SHM RX offset");
RADIO_SHM_ASSERT(offsetof(RadioShmLayout, tx) == 64u + sizeof(RadioShmRing), "SHM TX offset");
RADIO_SHM_ASSERT(sizeof(RadioShmLayout) == 64u + 2u * sizeof(RadioShmRing), "SHM mapping size");
#undef RADIO_SHM_ASSERT
