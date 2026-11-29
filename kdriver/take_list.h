/* SPDX-License-Identifier: GPL-2.0-only */
#pragma once

/* Caller holds the source list lock. The old entries can then be completed
 * and freed outside the lock without racing further insertions. */
inline void NekoTakeList(LIST_ENTRY *source, LIST_ENTRY *dest) {
  if (source->Flink == source) {
    dest->Flink = dest->Blink = dest;
    return;
  }
  dest->Flink = source->Flink;
  dest->Blink = source->Blink;
  dest->Flink->Blink = dest;
  dest->Blink->Flink = dest;
  source->Flink = source->Blink = source;
}
