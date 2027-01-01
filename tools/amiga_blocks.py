"""Find and unpack the compressed blocks on the Amiga disk images.  usage: amiga_blocks.py DISK [OUT_DIR]"""
import os
import sys

from gremlin_unpack import unpack

data = open(sys.argv[1], "rb").read()
for start in range(0, len(data), 0x200):
    try:
        out, used = unpack(data[start:start + 0x40000])
    except (ValueError, IndexError):
        continue
    if len(out) < 2000 or used < 600 or len(out) < used:
        continue
    print(f"{start:06x} packed {used:6} unpacked {len(out):6} {out[:20]!r}")
    if len(sys.argv) > 2:
        os.makedirs(sys.argv[2], exist_ok=True)
        open(os.path.join(sys.argv[2], f"{start:06x}.bin"), "wb").write(out)
