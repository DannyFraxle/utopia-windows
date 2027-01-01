"""Draw part of a memory dump as a picture, using the palette saved beside it.

usage: viewmem.py NAME SEGMENT WIDTH HEIGHT OUT.png   (reads NAME.mem and NAME.pal)
"""
import struct
import sys
import zlib

name, segment, width, height, out = sys.argv[1], int(sys.argv[2], 16), int(sys.argv[3]), int(sys.argv[4]), sys.argv[5]
mem = open(name + ".mem", "rb").read()
pal = open(name + ".pal", "rb").read()
colours = [bytes((pal[i * 4 + 2], pal[i * 4 + 1], pal[i * 4])) for i in range(256)]
rows = b""
for y in range(height):
    line = mem[segment * 16 + y * width:segment * 16 + (y + 1) * width]
    rows += b"\0" + b"".join(colours[v] for v in line)


def chunk(kind, data):
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))


open(out, "wb").write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                      + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
