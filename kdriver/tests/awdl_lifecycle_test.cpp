// SPDX-License-Identifier: GPL-2.0-only
#include <windows.h>
#include <winioctl.h>

#include "../awdl_event.h"
#include "../take_list.h"

static bool control_states() {
  for (unsigned n = 0; n <= 10; n++) {
    const unsigned long code = NEKO_IOCTL(n);
    const bool early = code == IOCTL_NEKO_ATTACH || code == IOCTL_NEKO_DETACH ||
                       code == IOCTL_NEKO_QUERY || code == IOCTL_NEKO_SET_COUNTRY;
    if (NekoCanRunControl(false, true, code) || NekoCanRunControl(false, false, code) ||
        NekoCanRunControl(true, false, code) != early || !NekoCanRunControl(true, true, code)) return false;
  }
  return true;
}

static bool event_output() {
  const unsigned char data[] = {1, 2, 3, 4};
  NEKO_EVENT event{};
  event.rate = 0x12345;
  for (unsigned short len = 0; len <= sizeof(data); len++) {
    unsigned char out[32];
    memset(out, 0xcc, sizeof(out));
    event.length = len;
    const size_t end = sizeof(event) + len;
    const size_t size = (end + 3) & ~size_t(3);
    if (NekoWriteEvent(out, size - 1, event, data) != 0) return false;
    for (auto b : out) if (b != 0xcc) return false;
    if (NekoWriteEvent(out, size, event, data) != size || memcmp(out, &event, sizeof(event)) ||
        memcmp(out + sizeof(event), data, len) || out[size] != 0xcc) return false;
    for (size_t p = end; p < size; p++) if (out[p] != 0) return false;
  }
  return true;
}

static bool drain() {
  LIST_ENTRY src{}, dest{}, nodes[2]{};
  for (unsigned count = 0; count <= 2; count++) {
    src.Flink = src.Blink = &src;
    for (unsigned i = 0; i < count; i++) {
      nodes[i].Blink = src.Blink;
      nodes[i].Flink = &src;
      src.Blink->Flink = &nodes[i];
      src.Blink = &nodes[i];
    }
    NekoTakeList(&src, &dest);
    if (src.Flink != &src || src.Blink != &src) return false;
    auto *p = &dest;
    for (unsigned i = 0; i < count; i++) {
      if (p->Flink != &nodes[i] || nodes[i].Blink != p) return false;
      p = p->Flink;
    }
    if (p->Flink != &dest || dest.Blink != p) return false;
  }
  return true;
}

int main() { return control_states() && event_output() && drain() ? 0 : 1; }
