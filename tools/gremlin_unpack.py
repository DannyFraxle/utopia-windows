"""Decompressor for the DOS game's packed data files (LZ + run-length).

Transcribed from the routine at 1ffe:0aec of the unpacked u.mdg.
usage: gremlin_unpack.py FILE...   (prints sizes and checks the whole file is consumed)
"""
import sys


def unpack(data: bytes):
    """Return (output, number of input bytes consumed)."""
    out = bytearray()
    i = 0

    def byte():
        nonlocal i
        value = data[i]
        i += 1
        return value

    def copy(distance, count):
        # distance is measured back from the byte just before the end of the copied run
        start = len(out) - 1 - distance
        if start < 0:
            raise ValueError(f"back-reference before start of output at input {i}")
        for k in range(count):
            out.append(out[start + k])

    while True:
        c = byte()
        if c == 0:
            return bytes(out), i
        if not c & 0x80:
            if not c & 0x40:                                   # literals
                n = c if not c & 0x20 else ((c & 0x1F) << 8 | byte()) + 0x20
                if i + n > len(data):
                    raise ValueError("literal run past end of input")
                out += data[i:i + n]
                i += n
            else:                                              # run of one value
                c &= 0xBF
                n = (c + 3) if not c & 0x20 else ((c & 0x1F) << 8 | byte()) + 0x24
                out += bytes([byte()]) * n
        elif not c & 0x40:                                     # short match
            length = 3 if c & 0x20 else 2
            copy((c & 0x1F) + length - 1, length)
        else:                                                  # long match
            c &= 0x3F
            distance = (c << 8 | byte()) & 0x3FF
            length = (c >> 2) + 4
            copy(distance + length - 1, length)


if __name__ == "__main__":
    for path in sys.argv[1:]:
        raw = open(path, "rb").read()
        try:
            result, used = unpack(raw)
            print(f"{path}: {len(raw)} -> {len(result)} bytes, consumed {used}/{len(raw)}")
        except (ValueError, IndexError) as error:
            print(f"{path}: FAILED ({error})")
