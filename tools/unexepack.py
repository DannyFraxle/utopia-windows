"""Unpack a Microsoft EXEPACK-compressed DOS executable.  usage: unexepack.py IN OUT"""
import struct
import sys


def unpack(data: bytes) -> bytes:
    h = struct.unpack("<14H", data[:28])
    magic, cblp, cp, _, cparhdr, minalloc, maxalloc, _, _, _, _, cs, _, _ = h
    assert magic == 0x5A4D, "not an MZ file"
    size = cp * 512 - (512 - cblp if cblp else 0)
    image = data[cparhdr * 16:size]
    base = cs * 16
    real_ip, real_cs, _, packsize, real_sp, real_ss, dest_paras, skip, sig = struct.unpack(
        "<9H", image[base:base + 18])
    assert sig == 0x4252, "no EXEPACK signature"

    out = bytearray(max(dest_paras * 16, base))
    out[:base] = image[:base]
    src = base - (skip - 1) * 16
    dst = (dest_paras - (skip - 1)) * 16
    while image[src - 1] == 0xFF:
        src -= 1
    while True:
        src -= 1
        command = image[src]
        src -= 2
        length = struct.unpack_from("<H", image, src)[0]
        if command & 0xFE == 0xB0:
            src -= 1
            dst -= length
            out[dst:dst + length] = bytes([image[src]]) * length
        elif command & 0xFE == 0xB2:
            src -= length
            dst -= length
            out[dst:dst + length] = image[src:src + length]
        else:
            raise ValueError(f"bad EXEPACK command {command:#x} at {src}")
        if command & 1:
            break
    out = out[:dest_paras * 16]

    # The relocation table follows the stub's error message, grouped by 64 KiB segment.
    marker = b"Packed file is corrupt"
    pos = image.index(marker, base) + len(marker)
    relocations = []
    for segment in range(16):
        count = struct.unpack_from("<H", image, pos)[0]
        pos += 2
        for _ in range(count):
            relocations.append((struct.unpack_from("<H", image, pos)[0], segment * 0x1000))
            pos += 2

    header_size = (28 + len(relocations) * 4 + 511) // 512 * 512
    total = header_size + len(out)
    header = struct.pack("<14H", 0x5A4D, total % 512, (total + 511) // 512, len(relocations),
                         header_size // 16, minalloc, maxalloc, real_ss, real_sp, 0,
                         real_ip, real_cs, 28, 0)
    header += b"".join(struct.pack("<HH", *r) for r in relocations)
    return header.ljust(header_size, b"\0") + bytes(out)


if __name__ == "__main__":
    result = unpack(open(sys.argv[1], "rb").read())
    open(sys.argv[2], "wb").write(result)
    print(f"{sys.argv[1]} -> {sys.argv[2]}: {len(result)} bytes, "
          f"{struct.unpack_from('<H', result, 6)[0]} relocations")
