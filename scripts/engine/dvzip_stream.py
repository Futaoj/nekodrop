# SPDX-License-Identifier: MIT
"""Bounded decoding of DVZip and gzip AirDrop uploads."""
import collections
import zlib

IO_CHUNK_BYTES = 512 * 1024


class UploadLimitError(ValueError):
    pass


class _DvzipStream:
    """Pull-based gzip/DVZip decoder feeding cpio.read_entries directly,
    eliminating the intermediate decoded temp file copy."""

    def __init__(self, source, byte_limit):
        self._source = source
        self._limit = byte_limit
        self.total = 0
        self._chunks = collections.deque()
        self._off = 0
        self._avail = 0
        self._eof = False
        self._source.seek(0)
        magic = self._source.read(2)
        self._source.seek(0)
        self._is_gzip = (magic == b'\x1f\x8b')
        self._gz = zlib.decompressobj(zlib.MAX_WBITS | 16) if self._is_gzip else None
        self._block_left = 0
        self._block_stored = False
        self._block_dec = None

    def _emit(self, data):
        if not data:
            return
        if self.total + len(data) > self._limit:
            raise UploadLimitError(
                f'decompressed archive exceeds {self._limit}-byte limit')
        self.total += len(data)
        self._chunks.append(data)
        self._avail += len(data)

    def _inflate_all(self, dec, data):
        while data:
            remaining = self._limit - self.total
            output = dec.decompress(data, min(IO_CHUNK_BYTES, remaining + 1))
            self._emit(output)
            if dec.unconsumed_tail:
                data = dec.unconsumed_tail
            else:
                return

    def _fill_one(self):
        if self._is_gzip:
            data = self._source.read(IO_CHUNK_BYTES)
            if not data:
                self._emit(self._gz.flush())
                if not self._gz.eof:
                    raise ValueError('truncated gzip body')
                self._eof = True
                return
            self._inflate_all(self._gz, data)
            if self._gz.unused_data:
                raise ValueError('gzip body has trailing data')
            return
        if self._block_left == 0:
            if self._block_dec is not None:
                self._emit(self._block_dec.flush())
                if not self._block_dec.eof:
                    raise ValueError('truncated compressed block')
                self._block_dec = None
                if self._avail:
                    return
            header = self._source.read(4)
            if not header:
                self._eof = True
                return
            if len(header) != 4:
                raise ValueError(f'truncated DVZip block header: {len(header)} bytes')
            value = int.from_bytes(header, 'big')
            self._block_left = value & 0x7fffffff
            self._block_stored = bool(value & 0x80000000)
            self._block_dec = None if self._block_stored else zlib.decompressobj()
            if self._block_left == 0:
                return
        data = self._source.read(min(self._block_left, IO_CHUNK_BYTES))
        if not data:
            kind = 'stored' if self._block_stored else 'compressed'
            raise ValueError(f'truncated {kind} block: {self._block_left} bytes missing')
        self._block_left -= len(data)
        if self._block_stored:
            self._emit(data)
        else:
            self._inflate_all(self._block_dec, data)
            if self._block_dec.unused_data:
                raise ValueError('compressed block has trailing data')
            if self._block_left == 0:
                self._emit(self._block_dec.flush())
                if not self._block_dec.eof:
                    raise ValueError('truncated compressed block')
                self._block_dec = None

    def read(self, size=-1):
        if size == 0:
            return b''
        if size < 0:
            while not self._eof:
                self._fill_one()
            size = self._avail
        else:
            while self._avail < size and not self._eof:
                self._fill_one()
        if self._avail == 0:
            return b''
        want = min(size, self._avail)
        head = self._chunks[0]
        head_rem = len(head) - self._off
        if head_rem >= want:
            if self._off == 0 and head_rem == want:
                self._chunks.popleft()
                self._avail -= want
                return head
            out = head[self._off:self._off + want]
            self._off += want
            self._avail -= want
            if self._off == len(head):
                self._chunks.popleft()
                self._off = 0
            return out
        parts = []
        left = want
        while left:
            head = self._chunks[0]
            if self._off:
                head = head[self._off:]
                self._off = 0
            if len(head) <= left:
                self._chunks.popleft()
                parts.append(head)
                left -= len(head)
            else:
                parts.append(head[:left])
                self._chunks[0] = head[left:]
                left = 0
        self._avail -= want
        return b''.join(parts)

    def drain(self):
        """Consume trailing CPIO padding and verify clean gzip/DVZip EOF."""
        while not self._eof:
            self._chunks.clear()
            self._off = 0
            self._avail = 0
            self._fill_one()
        return self.total
