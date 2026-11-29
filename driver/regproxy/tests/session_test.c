/* SPDX-License-Identifier: MIT */
#include <windows.h>
#include <winioctl.h>
#include <stdio.h>
#include <stdlib.h>
#include "../regproxy_session.h"

#define CHECK(condition) do { if (!(condition)) { \
  fprintf(stderr, "line %d: %s\n", __LINE__, #condition); exit(1); \
} } while (0)

static REGPROXY_SESSION session;
static unsigned drains;
static int device, owner, other;
C_ASSERT(((IOCTL_REGPROXY_GET_INFO >> 14) & 3u) == 3u);
C_ASSERT(((IOCTL_REGPROXY_BATCH >> 14) & 3u) == 3u);
C_ASSERT(((IOCTL_REGPROXY_SET_CLOSE_OPS >> 14) & 3u) == 3u);

static void record_drain(void *target, REGPROXY_OP *ops, size_t count) {
  CHECK(target == &device && session.in_d0 && session.owner == &owner);
  CHECK(ops == session.close_ops && count == 2);
  CHECK(ops[0].offset == 8 && ops[1].offset == 16);
  drains++;
}

int main(void) {
  session.owner = &owner;
  session.in_d0 = true;
  session.close_ops[0].offset = 8;
  session.close_ops[1].offset = 16;
  session.close_op_count = 2;
  CHECK(rp_session_ready(&session, &owner) && !rp_session_ready(&session, &other));
  rp_close_session(&session, &other, &device, record_drain);
  CHECK(session.owner == &owner && session.close_op_count == 2 && drains == 0);
  rp_leave_d0(&session, &device, record_drain);
  CHECK(!rp_session_ready(&session, &owner) && drains == 1);
  rp_leave_d0(&session, &device, record_drain);
  CHECK(drains == 1 && session.close_op_count == 2);
  session.in_d0 = true;
  rp_close_session(&session, &owner, &device, record_drain);
  CHECK(drains == 2 && !session.owner && !session.close_op_count);
  CHECK(!rp_session_ready(&session, &owner) && !rp_session_ready(&session, NULL));
  rp_leave_d0(&session, &device, record_drain);
  CHECK(drains == 2);
  session.owner = &owner;
  session.close_op_count = 2;
  rp_close_session(&session, &owner, &device, record_drain);
  CHECK(drains == 2 && !session.owner && !session.close_op_count);
  puts("RegProxy access, ownership, suspend/resume and cleanup checks passed");
  return 0;
}
