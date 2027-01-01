"""Map the compressed blocks on an Amiga disk: which hold modules, code or samples."""
import sys

from gremlin_unpack import unpack

data = open(sys.argv[1], "rb").read()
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
    signed = [b - 256 if b > 127 else b for b in out[:60000]]
    smooth = sum(abs(a - b) for a, b in zip(signed, signed[1:])) / len(signed)
    jsr = out.count(b"\x4e\x75")
    dma = out.count(b"\x00\xdf\xf0") + out.count(b"\xdf\xf0\x96")
    print(f"{start:06x} packed {used:6} unpacked {len(out):6} mod={out[1080:1084] == b'M.K.'} rts={jsr:4} chipregs={dma:3} roughness={smooth:5.1f}")
