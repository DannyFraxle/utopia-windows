"""List the instruments and sound entries of the Roland (.grd) files.  usage: grd_instruments.py FILE..."""
import sys

from gremlin_unpack import unpack

for path in sys.argv[1:]:
    d = unpack(open(path, "rb").read())[0]
    w = lambda o: int.from_bytes(d[o:o + 2], "little")
    table = 0x958 if w(0) >= 0x9AB6 else 0x918
    order, last = d[0x18:0x18 + 0x7F], max(d[0x18:0x18 + 0x7F])
    base = w(table + 2 * (last + 1)) * 16 + table
    print(path, f"version {w(0):04x} channels-per-row {d[table - 0x840]}")
    for i in range(64):
        if not d[0x98 + i * 2]:
            continue
        at = base + 0x100 * sum(1 for k in range(i) if d[0x98 + k * 2])
        rec = d[at:at + 0x16]
        print(f"  inst {i:2} vol {d[0x99 + i * 2]:3} group {rec[0]} number {rec[1]:3} name {rec[8:18]!r}")
    for n in range(128):
        e = d[table - 0x800 + 16 * n: table - 0x800 + 16 * n + 16]
        if e[13]:
            print(f"  sound {n:2} {e[:8]!r} orders {e[10]}-{e[11]} loop {e[12]} channels {e[13]}")
