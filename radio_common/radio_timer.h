// SPDX-License-Identifier: GPL-2.0-only
#pragma once

#include <windows.h>
#include <timeapi.h>

class RadioTimer {
public:
  RadioTimer() = default;
  RadioTimer(const RadioTimer &) = delete;
  RadioTimer &operator=(const RadioTimer &) = delete;
  ~RadioTimer() { set_active(false); }

  void set_active(bool active) {
    if (active == _active) return;
    if (active) _active = timeBeginPeriod(1) == TIMERR_NOERROR;
    else {
      timeEndPeriod(1);
      _active = false;
    }
  }

private:
  bool _active = false;
};
