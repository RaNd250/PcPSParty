#!/usr/bin/env python3
"""Generate the placeholder package PNGs (standard library only: zlib + struct).

Usage: python3 xbox/tools/generate_assets.py [output_dir]
Default output: xbox/src/SquadDock.Xbox/Assets (git-ignored, generated, never committed).

The artwork mirrors xbox/assets-src/logo.svg (same rectangles, same colours) and is an
original placeholder. No third-party or platform artwork is used or fetched.
"""
import os
import struct
import sys
import zlib

BACKGROUND = (0x10, 0x14, 0x18, 255)
# (x0, y0, x1, y1, colour) in 0..100 logo space, same as logo.svg.
SHAPES = [
    (14, 30, 28, 60, (0xF2, 0xF5, 0xF8, 255)),
    (32, 30, 46, 60, (0xF2, 0xF5, 0xF8, 255)),
    (50, 30, 64, 60, (0xF2, 0xF5, 0xF8, 255)),
    (68, 30, 82, 60, (0xF2, 0xF5, 0xF8, 255)),
    (10, 66, 90, 76, (0x5C, 0xC8, 0xFF, 255)),
]

# File name -> (width, height). Must match the manifest and the csproj.
ASSETS = {
    "Square44x44Logo.png": (44, 44),
    "Square150x150Logo.png": (150, 150),
    "Wide310x150Logo.png": (310, 150),
    "StoreLogo.png": (50, 50),
    "SplashScreen.png": (620, 300),
}


def _chunk(kind, data):
    body = kind + data
    return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)


def render_png(width, height):
    """Logo centred in a square cell of side min(width, height), on the background."""
    side = min(width, height)
    left = (width - side) // 2
    top = (height - side) // 2
    base = bytes(BACKGROUND) * width
    raw = bytearray()
    for y in range(height):
        row = bytearray(base)
        ly = (y - top) * 100.0 / side
        if 0 <= ly < 100:
            for x0, y0, x1, y1, colour in SHAPES:
                if y0 <= ly < y1:
                    px0 = left + int(round(x0 * side / 100.0))
                    px1 = left + int(round(x1 * side / 100.0))
                    row[px0 * 4:px1 * 4] = bytes(colour) * (px1 - px0)
        raw.append(0)  # PNG filter type: none
        raw.extend(row)
    header = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)  # 8-bit RGBA
    return (
        b"\x89PNG\r\n\x1a\n"
        + _chunk(b"IHDR", header)
        + _chunk(b"IDAT", zlib.compress(bytes(raw), 9))
        + _chunk(b"IEND", b"")
    )


def generate(output_dir):
    os.makedirs(output_dir, exist_ok=True)
    written = []
    for name, (width, height) in sorted(ASSETS.items()):
        path = os.path.join(output_dir, name)
        with open(path, "wb") as handle:
            handle.write(render_png(width, height))
        written.append(path)
    return written


def main(argv):
    here = os.path.dirname(os.path.abspath(__file__))
    default = os.path.join(here, "..", "src", "SquadDock.Xbox", "Assets")
    target = os.path.normpath(argv[1] if len(argv) > 1 else default)
    for path in generate(target):
        print("wrote", path)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
