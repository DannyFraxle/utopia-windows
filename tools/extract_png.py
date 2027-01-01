"""Convert the user's own 320x200 VGA screens to PNG, for checking the decoder.

usage: extract_png.py GAME_DIR UNPACKED_EXE PALETTE_OFFSET OUT_DIR NAME...
PALETTE_OFFSET is an offset into the executable's load image (256 x 6-bit RGB).
"""
import os
import struct
import sys
import zlib

from gremlin_unpack import unpack


def write_png(path, width, height, rgb):
    def chunk(tag, body):
        return struct.pack(">I", len(body)) + tag + body + struct.pack(">I", zlib.crc32(tag + body))

    rows = b"".join(b"\0" + rgb[y * width * 3:(y + 1) * width * 3] for y in range(height))
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">2I5B", width, height, 8, 2, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def main():
    game, exe_path, offset, out, *names = sys.argv[1:]
    exe = open(exe_path, "rb").read()
    image = exe[struct.unpack_from("<H", exe, 8)[0] * 16:]
    start = int(offset, 0)
    palette = [bytes(min(255, v * 255 // 63) for v in image[start + i * 3:start + i * 3 + 3])
               for i in range(256)]
    os.makedirs(out, exist_ok=True)
    for name in names:
        pixels, _ = unpack(open(os.path.join(game, name), "rb").read())
        width, height = 320, len(pixels) // 320
        write_png(os.path.join(out, name.replace(".", "_") + ".png"), width, height,
                  b"".join(palette[p] for p in pixels[:width * height]))


if __name__ == "__main__":
    main()
