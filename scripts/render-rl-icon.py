#!/usr/bin/env python3
"""Refresh the checked-in application icons after editing the brand SVG.
Requires rsvg-convert only on the artwork author's machine.
"""
from pathlib import Path
import struct
import subprocess

root = Path(__file__).resolve().parents[1]
brand = root / 'src/Re.Cli.App/Brand'
svg = (brand / 'rl.svg').read_bytes()


def raster(size, source):
    return subprocess.check_output(['rsvg-convert', '-w', str(size), '-h', str(size)], input=source)


def write_ico(path, source, sizes):
    """Write PNG-compressed ICO frames; 0 is the on-disk representation of 256."""
    frames = [raster(n, source) for n in sizes]
    header = bytearray(struct.pack('<HHH', 0, 1, len(frames)))
    offset = len(header) + 16 * len(frames)
    for n, frame in zip(sizes, frames):
        header.extend(struct.pack('<BBBBHHII', n % 256, n % 256, 0, 0, 1, 32, len(frame), offset))
        offset += len(frame)
    path.write_bytes(header + b''.join(frames))


write_ico(brand / 'rl.ico', svg, (16, 24, 32, 48, 64, 128, 256))
