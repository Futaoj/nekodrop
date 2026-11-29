// SPDX-License-Identifier: GPL-2.0-only
#pragma once

/* All calls belong to the serialized HAL owner. A callback can re-enter the
 * HAL and must finish using its arguments before the outer call frees them. */
class HalResourceGuard {
public:
  bool failed() const { return _failed; }

  template<class Work, class R, class Abandon, class Release>
  __declspec(noinline) R run(const Work &work, R failure, const Abandon &abandon, const Release &release) {
    if (_failed) return failure;
    ++_depth;
    R result = failure;
    __try {
      result = work();
    } __except (GetExceptionCode() == STATUS_INSUFFICIENT_RESOURCES ? EXCEPTION_EXECUTE_HANDLER
                                                                    : EXCEPTION_CONTINUE_SEARCH) {
      _failed = true;
      abandon();
    }
    if (_failed) result = failure;
    if (--_depth == 0 && _failed) {
      release();
      _failed = false;
    }
    return result;
  }

private:
  unsigned _depth = 0;
  bool _failed = false;
};
