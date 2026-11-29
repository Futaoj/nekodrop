# SPDX-License-Identifier: MIT
"""Bounded, ordered background writes for AirDrop uploads."""
import queue
import threading


class AsyncBufferedWriter:
    """Offloads raw temp-file writes to a daemon thread so TLS reads never
    stall on synchronous NTFS writes."""

    def __init__(self, target, max_pending=32):
        if max_pending < 1:
            raise ValueError("max_pending must be positive")
        self._target = target
        self._queue = queue.Queue(maxsize=max_pending)
        self._error = None
        self._closed = False
        self._thread = threading.Thread(target=self._run, name='nekodrop-rx-writer', daemon=True)
        self._thread.start()

    def _run(self):
        while True:
            item = self._queue.get()
            if item is None:
                return
            if self._error is not None:
                continue
            try:
                written = self._target.write(item)
                if written != len(item):
                    self._error = OSError(f'short async write: {written} of {len(item)} bytes')
            except Exception as exc:
                self._error = exc

    def write(self, data):
        if self._closed:
            raise ValueError("writer is closed")
        if self._error is not None:
            raise self._error
        if not data:
            return 0
        self._queue.put(data)
        if self._error is not None:
            raise self._error
        return len(data)

    def close(self):
        if not self._closed:
            self._closed = True
            self._queue.put(None)
            self._thread.join()
        if self._error is not None:
            raise self._error
        if hasattr(self._target, 'flush'):
            self._target.flush()

    def abort(self):
        if not self._closed:
            self._closed = True
            while True:
                try:
                    self._queue.get_nowait()
                except queue.Empty:
                    break
            self._queue.put(None)
            self._thread.join()
