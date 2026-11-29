#!/usr/bin/env python3
"""Refresh the checked-in terminal sprite and application icon after editing rl.svg.
Requires rsvg-convert and Pillow only on the artwork author's machine.
"""
from io import BytesIO
from pathlib import Path
import struct
import subprocess
from xml.etree import ElementTree

from PIL import Image

brand = Path(__file__).resolve().parents[1] / 'src/Re.Cli.App/Brand'
svg = (brand / 'rl.svg').read_bytes()
colors = list(dict.fromkeys(p.attrib['fill'] for p in ElementTree.fromstring(svg) if 'fill' in p.attrib))
inks = [bytes.fromhex(color[1:]) for color in colors]


def raster(size, *, snap=False):
    source = svg.replace(b'<svg ', b'<svg shape-rendering="crispEdges" ', 1) if snap else svg
    return subprocess.check_output(['rsvg-convert', '-w', str(size), '-h', str(size)], input=source)


def index(pixel):
    if pixel[3] < 128:
        return '.'
    closest = min(range(len(inks)), key=lambda i: sum((a - b) ** 2 for a, b in zip(pixel[:3], inks[i])))
    return chr(ord('A') + closest)


image = Image.open(BytesIO(raster(32, snap=True))).convert('RGBA')
rows = [''.join(index(image.getpixel((x, y))) for x in range(32)) for y in range(32)]
(brand / 'rl.sprite').write_text('\n'.join([' '.join(colors), *rows]) + '\n', encoding='ascii')

# ICO frame directories precede the images; 0 is the on-disk representation of 256.
sizes = (16, 24, 32, 48, 64, 128, 256)
frames = [raster(n) for n in sizes]
header = bytearray(struct.pack('<HHH', 0, 1, len(frames)))
offset = len(header) + 16 * len(frames)
for n, frame in zip(sizes, frames):
    header.extend(struct.pack('<BBBBHHII', n % 256, n % 256, 0, 0, 1, 32, len(frame), offset))
    offset += len(frame)
(brand / 'rl.ico').write_bytes(header + b''.join(frames))
