"""Gdterm single-file ZMODEM sender: Python 3 standard library, memory-only.

/dev/tty carries the protocol; the shell regains its terminal attributes on exit.
"""
import binascii
import os
import select
import signal
import stat
import struct
import sys
import termios
import time
import tty


class Cancelled(Exception):
    pass


def crc(data):
    return struct.pack('>H', binascii.crc_hqx(data, 0))


def write(data):
    while data:
        if not select.select([], [fd], [], 30)[1]:
            raise RuntimeError('write timeout')
        count = os.write(fd, data)
        if count == 0:
            raise RuntimeError('terminal closed')
        data = data[count:]


def header(kind, position=0):
    body = struct.pack('<BI', kind, position)
    write(b'**\x18B' + binascii.hexlify(body + crc(body)) + b'\r\n')


def escaped(data):
    result = bytearray()
    for value in data:
        if value & 0x60 == 0 or value in (127, 255):
            result.extend((24, 108 if value == 127 else 109 if value == 255 else value ^ 64))
        else:
            result.append(value)
    return bytes(result)


def packet(data):
    write(escaped(data) + b'\x18k' + escaped(crc(data + b'k')))


def reply(timeout=30):
    deadline = time.monotonic() + timeout
    while True:
        if b'\x18' * 5 in incoming:
            raise Cancelled('cancelled by receiver')
        start = incoming.find(b'**\x18B')
        if start >= 0 and len(incoming) >= start + 20:
            frame = bytes(incoming[start + 4:start + 18])
            del incoming[:start + 20]
            try:
                body = binascii.unhexlify(frame)
            except binascii.Error:
                continue
            if crc(body[:5]) == body[5:]:
                kind, position = struct.unpack('<BI', body[:5])
                if kind in (7, 16, 19):
                    raise Cancelled('receiver aborted')
                return kind, position
            continue
        if len(incoming) > 128:
            del incoming[:-20]
        left = deadline - time.monotonic()
        if left <= 0 or not select.select([fd], [], [], left)[0]:
            raise RuntimeError('receiver timeout')
        chunk = os.read(fd, 4096)
        if not chunk:
            raise RuntimeError('terminal closed')
        incoming.extend(chunk)


def interrupted(signum, frame):
    raise RuntimeError('signal ' + str(signum))


fd = None
saved = None
started = False
incoming = bytearray()
problem = None
try:
    for sig in (signal.SIGHUP, signal.SIGTERM, signal.SIGINT):
        signal.signal(sig, interrupted)
    # Nonblocking open rejects FIFOs without waiting for a writer.
    with os.fdopen(os.open(sys.argv[1], os.O_RDONLY | os.O_NONBLOCK), 'rb') as source:
        before = os.fstat(source.fileno())
        if not stat.S_ISREG(before.st_mode) or before.st_size > 0xffffffff:
            raise RuntimeError('requires a regular file smaller than 4 GiB')
        name = os.fsencode(os.path.basename(sys.argv[1]))
        name.decode('utf-8')  # also works when an older Python uses an ASCII process locale
        meta = name + b'\0' + str(before.st_size).encode('ascii') + b'\0'
        fd = os.open('/dev/tty', os.O_RDWR | os.O_NONBLOCK)
        saved = termios.tcgetattr(fd)
        tty.setraw(fd, termios.TCSANOW)
        started = True
        header(0)
        if reply(300)[0] != 1:
            raise RuntimeError('expected ZRINIT')
        for attempt in range(10):
            header(4)
            packet(meta)
            kind, position = reply()
            if kind == 9:
                break
        else:
            raise RuntimeError('file header rejected')
        retries = 0
        while True:
            if not 0 <= position <= before.st_size:
                raise RuntimeError('invalid receiver offset')
            source.seek(position)
            if position < before.st_size:
                data = source.read(min(32768, before.st_size - position))
                if not data:
                    raise RuntimeError('source file changed')
                header(10, position)
                packet(data)
                kind, offset = reply()
                if kind == 3 and offset == position + len(data):
                    position = offset
                    retries = 0
                    continue
            else:
                after = os.fstat(source.fileno())
                if (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
                    raise RuntimeError('source file changed')
                header(11, position)
                kind, offset = reply()
                if kind == 1:
                    break
            retries += 1
            if kind != 9 or retries > 10:
                raise RuntimeError('data rejected')
            position = offset
        header(8)
        if reply()[0] != 8:
            raise RuntimeError('expected ZFIN')
        write(b'OO')
except Exception as error:
    problem = error
    if started and not isinstance(error, Cancelled):
        try:
            write(b'\x18' * 8 + b'\x08' * 8)
        except Exception:
            pass
finally:
    if saved is not None:
        try:
            termios.tcflush(fd, termios.TCIFLUSH)
            termios.tcsetattr(fd, termios.TCSANOW, saved)
        except OSError:
            pass
    if fd is not None:
        os.close(fd)
if problem is not None:
    print('\r\nGdterm download: ' + str(problem), file=sys.stderr)
    sys.exit(1)
