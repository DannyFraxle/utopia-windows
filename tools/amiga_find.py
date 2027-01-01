"""Unpack every block on an Amiga disk into OUT_DIR and report audio hardware references."""
import os
import sys

from gremlin_unpack import unpack

data = open(sys.argv[1], "rb").read()
out_dir = sys.argv[2]
os.makedirs(out_dir, exist_ok=True)
periods = bytes.fromhex("0358032802fa02d002a60280")
end = 0
for start in range(0, len(data), 0x200):
    if start < end:
        continue
    try:
        out, used = unpack(data[start:start + 0x40000])
    except (ValueError, IndexError):
        continue
    if used < 1500 or len(out) < used or len(out) > 600_000:
        continue
    end = start + used
    open(os.path.join(out_dir, f"{start:06x}.bin"), "wb").write(out)
    refs = {r: out.count(bytes.fromhex("00dff0" + r)) for r in ("a0", "a4", "a6", "a8", "96", "b0", "c0", "d0")}
    refs = {k: v for k, v in refs.items() if v}
    if refs or periods in out:
        print(f"{start:06x} {len(out):6} periods@{out.find(periods):6} {refs}")
