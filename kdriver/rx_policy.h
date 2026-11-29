/* SPDX-License-Identifier: GPL-2.0-only */
#pragma once

#include <stddef.h>
#include <string.h>

namespace neko_rx {
inline unsigned data_header_length(const unsigned char *frame) {
  const bool qos = (frame[0] & 0x80) != 0;
  return 24u + ((frame[1] & 3) == 3 ? 6u : 0u) + (qos ? 2u : 0u) +
         (qos && (frame[1] & 0x80) ? 4u : 0u);
}

// The Intel RX descriptor uses bit 11 for DEC_DONE and bit 6 for MIC_OK.
inline bool authenticated(unsigned short status) {
  constexpr unsigned required = (1u << 11) | (1u << 6);
  return (status & required) == required;
}

inline bool data_payload(const unsigned char *frame, size_t length, const unsigned char *station,
                         const unsigned char *ap, bool rsn, bool has_key, unsigned short status,
                         bool mic_stripped, const unsigned char *&payload, size_t &bytes) {
  if (length < 24 || (frame[0] & 0x4f) != 0x08 || (frame[1] & 3) != 2) return false;
  if (!(frame[4] & 1) && memcmp(frame + 4, station, 6) != 0) return false;
  if (memcmp(frame + 10, ap, 6) != 0) return false;
  const unsigned header = data_header_length(frame);
  if (length < header) return false;
  payload = frame + header;
  bytes = length - header;
  const bool protected_frame = (frame[1] & 0x40) != 0;
  if (protected_frame) {
    const unsigned overhead = mic_stripped ? 8u : 16u;
    if (!authenticated(status) || bytes < overhead) return false;
    payload += 8; // CCMP header
    bytes -= overhead;
  }
  if (bytes < 8 || memcmp(payload, "\xaa\xaa\x03", 3) != 0) return false;
  if (rsn && !protected_frame)
    return !has_key && memcmp(payload, "\xaa\xaa\x03\x00\x00\x00\x88\x8e", 8) == 0;
  return true;
}

inline bool disconnect_reason(const unsigned char *body, size_t length, bool protected_frame, bool mfp,
                              unsigned short status, bool mic_stripped, unsigned short &reason) {
  if (protected_frame) {
    if (!authenticated(status) || length < (mic_stripped ? 10u : 18u)) return false;
    body += 8;
  } else if (mfp || length < 2) {
    return false;
  }
  reason = static_cast<unsigned short>(body[0] | (body[1] << 8));
  return true;
}
} // namespace neko_rx
