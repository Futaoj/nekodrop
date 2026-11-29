/* SPDX-License-Identifier: GPL-2.0-only */
#pragma once
#include <string.h>
#include "nekoioctl.h"

inline bool NekoCanRunControl(bool hwOpen, bool attached, unsigned long code) {
  return hwOpen && (attached || code == IOCTL_NEKO_ATTACH || code == IOCTL_NEKO_QUERY ||
                    code == IOCTL_NEKO_SET_COUNTRY || code == IOCTL_NEKO_DETACH);
}

inline size_t NekoWriteEvent(unsigned char *out, size_t cap, const NEKO_EVENT &event,
                             const unsigned char *data) {
  const size_t end = sizeof(event) + event.length;
  const size_t size = (end + 3) & ~size_t(3);
  if (size > cap) return 0;
  memcpy(out, &event, sizeof(event));
  if (event.length) memcpy(out + sizeof(event), data, event.length);
  memset(out + end, 0, size - end);
  return size;
}
