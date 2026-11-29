/* SPDX-License-Identifier: MIT */
#pragma once
#include <stdbool.h>
#include <stddef.h>
#include "regproxy_ioctl.h"

/* The caller holds the device lock across each transition and the DMA drain.
 * A client may keep its handle and registered stop sequence across sleep. */
typedef struct _REGPROXY_SESSION {
  bool in_d0;
  void *owner;
  REGPROXY_OP close_ops[REGPROXY_MAX_CLOSE_OPS];
  size_t close_op_count;
} REGPROXY_SESSION;

typedef void (*REGPROXY_DRAIN)(void *device, REGPROXY_OP *ops, size_t count);

static inline bool rp_session_ready(const REGPROXY_SESSION *session, void *file) {
  return file && file == session->owner && session->in_d0;
}

static inline void rp_leave_d0(REGPROXY_SESSION *session, void *device,
                               REGPROXY_DRAIN drain) {
  if (session->in_d0 && session->close_op_count)
    drain(device, session->close_ops, session->close_op_count);
  session->in_d0 = false;
}

static inline void rp_close_session(REGPROXY_SESSION *session, void *file,
                                    void *device, REGPROXY_DRAIN drain) {
  if (!file || file != session->owner) return;
  if (session->in_d0 && session->close_op_count)
    drain(device, session->close_ops, session->close_op_count);
  session->close_op_count = 0;
  session->owner = NULL;
}
