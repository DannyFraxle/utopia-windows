"""Cut the game's code segment out of a memory dump and list the likely routine starts.

usage: codeseg.py DUMP SEGMENT OUT   (prints hex offsets for DisasmRaw.java)
"""
import sys

mem = open(sys.argv[1], "rb").read()
base = int(sys.argv[2], 16) * 16
code = mem[base:base + 0x10000]
open(sys.argv[3], "wb").write(code)
starts = {0x7E69}
for i in range(len(code) - 3):
    if code[i] == 0xE8:
        target = (i + 3 + int.from_bytes(code[i + 1:i + 3], "little")) & 0xFFFF
        # a call target usually follows a return
        if target > 0 and code[target - 1] in (0xC3, 0xCB, 0xCF):
            starts.add(target)
# drawing routines are reached through per-video-mode jump tables: JMP CS:[BX+table]
for i in range(len(code) - 5):
    if code[i:i + 3] == b"\x2e\xff\xa7":
        table = int.from_bytes(code[i + 3:i + 5], "little")
        for n in range(3):
            starts.add(int.from_bytes(code[table + 2 * n:table + 2 * n + 2], "little"))
print(" ".join(f"{s:x}" for s in sorted(starts)))
