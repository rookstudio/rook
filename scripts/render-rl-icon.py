#!/usr/bin/env python3
"""Refresh the checked-in terminal sprite and application icons after editing the brand SVG.
Requires rsvg-convert and Pillow only on the artwork author's machine.
"""
from io import BytesIO
from pathlib import Path
import re
import struct
import subprocess
from xml.etree import ElementTree

from PIL import Image

root = Path(__file__).resolve().parents[1]
brand = root / 'src/Re.Cli.App/Brand'
svg = (brand / 'rl.svg').read_bytes()
hex_color = re.compile(r'^#[0-9A-Fa-f]{6}$')
colors = []
for element in ElementTree.fromstring(svg).iter():
    for attribute in ('fill', 'stop-color'):
        color = element.attrib.get(attribute)
        if color and hex_color.match(color) and color not in colors:
            colors.append(color)
inks = [bytes.fromhex(color[1:]) for color in colors]


def raster(size, source=svg, *, snap=False):
    if snap:
        source = source.replace(b'<svg ', b'<svg shape-rendering="crispEdges" ', 1)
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


def index(pixel):
    if pixel[3] < 128:
        return '.'
    closest = min(range(len(inks)), key=lambda i: sum((a - b) ** 2 for a, b in zip(pixel[:3], inks[i])))
    return chr(ord('A') + closest)


image = Image.open(BytesIO(raster(32, snap=True))).convert('RGBA')
rows = [''.join(index(image.getpixel((x, y))) for x in range(32)) for y in range(32)]
(brand / 'rl.sprite').write_text('\n'.join([' '.join(colors), *rows]) + '\n', encoding='ascii')

write_ico(brand / 'rl.ico', svg, (16, 24, 32, 48, 64, 128, 256))

desktop_svg = (root / 'apps/desktop/linux/relauncher.svg').read_bytes()
write_ico(root / 'apps/desktop/windows/runner/resources/app_icon.ico',
          desktop_svg, (16, 24, 32, 48, 64, 128, 256))

macos = root / 'apps/desktop/macos/Runner/Assets.xcassets/AppIcon.appiconset'
# Apple masks app icons itself, so its frames must be opaque edge to edge rather than carry the
# rounded-square window used by the Linux and Windows marks.
macos_svg = desktop_svg.replace(
    b'<rect x="8" y="8" width="496" height="496" rx="112" fill="url(#bg)"/>',
    b'<rect width="512" height="512" fill="url(#bg)"/>',
).replace(
    b'<rect x="8.5" y="8.5" width="495" height="495" rx="111.5" fill="none" '
    b'stroke="#fff" stroke-opacity=".08"/>',
    b'',
)
for size in (16, 32, 64, 128, 256, 512, 1024):
    (macos / f'app_icon_{size}.png').write_bytes(raster(size, macos_svg))

assets = root / 'apps/desktop/assets/brand'
assets.mkdir(parents=True, exist_ok=True)
(assets / 'rook-mark.png').write_bytes(raster(256, desktop_svg))
