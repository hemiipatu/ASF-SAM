#!/usr/bin/env python3
"""Extract assemblies from a .NET single-file bundle (e.g. ASF's ArchiSteamFarm.exe).

Usage: python3 -I extract_bundle.py <bundle.exe> <out_dir>
"""
import os
import struct
import sys
import zlib

SIGNATURE = bytes([
    0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
    0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae,
])


def read_string(data, pos):
    length, shift = 0, 0
    while True:
        b = data[pos]
        pos += 1
        length |= (b & 0x7F) << shift
        if b < 0x80:
            break
        shift += 7
    return data[pos:pos + length].decode("utf-8"), pos + length


def main():
    bundle, out_dir = sys.argv[1], sys.argv[2]
    data = open(bundle, "rb").read()
    sig = data.find(SIGNATURE)
    if sig < 8:
        sys.exit("not a single-file bundle")
    (header_offset,) = struct.unpack_from("<q", data, sig - 8)
    pos = header_offset
    major, minor, count = struct.unpack_from("<IIi", data, pos)
    pos += 12
    _, pos = read_string(data, pos)  # bundle id
    if major >= 2:
        pos += 8 * 4 + 8  # deps.json, runtimeconfig.json offsets/sizes, flags
    os.makedirs(out_dir, exist_ok=True)
    for _ in range(count):
        offset, size = struct.unpack_from("<qq", data, pos)
        pos += 16
        compressed = 0
        if major >= 6:
            (compressed,) = struct.unpack_from("<q", data, pos)
            pos += 8
        pos += 1  # file type
        path, pos = read_string(data, pos)
        name = os.path.basename(path.replace("\\", "/"))
        if not name or name in (".", ".."):
            continue
        blob = data[offset:offset + (compressed or size)]
        if compressed:
            blob = zlib.decompress(blob, -15)
        with open(os.path.join(out_dir, name), "wb") as f:
            f.write(blob)
    print(f"bundle v{major}.{minor}: extracted {count} files to {out_dir}")


if __name__ == "__main__":
    main()
