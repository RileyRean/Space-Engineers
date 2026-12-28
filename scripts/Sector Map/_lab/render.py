"""Paints what the lab recorded: python render.py <folder with .tsv files>. Needs Pillow.

The shapes stand in for the game's own sprites and the font differs from the game's.
"""
import math
import sys
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw, ImageFont

ZOOM = 2


def shape(name, w, h):
    s = 4
    m = Image.new('L', (max(1, w) * s, max(1, h) * s))
    d, W, H = ImageDraw.Draw(m), m.width - 1, m.height - 1
    if name == 'Circle':
        d.ellipse([0, 0, W, H], fill=255)
    elif name == 'CircleHollow':
        d.ellipse([0, 0, W, H], fill=255)
        t = 0.055
        d.ellipse([W * t, H * t, W * (1 - t), H * (1 - t)], fill=0)
    elif name == 'Triangle':
        d.polygon([(W / 2, 0), (W, H), (0, H)], fill=255)
    elif name == 'SquareSimple':
        d.rectangle([0, 0, W, H], fill=255)
    else:
        raise SystemExit('Unknown sprite ' + name)
    return m


for path in sorted(Path(sys.argv[1]).glob('*.tsv')):
    rows = [line.split('\t') for line in path.read_text(encoding='utf-8-sig').splitlines()]
    W, H = (int(float(v)) * ZOOM for v in rows[0])
    screen = Image.new('RGB', (W, H), (4, 5, 9))
    for kind, data, x, y, w, h, r, g, b, a, turn, align in rows[1:]:
        x, y, w, h, turn = (float(v) for v in (x, y, w, h, turn))
        x, y, w, h, r, g, b, a = x * ZOOM, y * ZOOM, w * ZOOM, h * ZOOM, int(r), int(g), int(b), int(a)
        if kind == 'TEXT' and data and ord(data[0]) >= 0xE100:
            # A picture made of the coloured squares in the Monospace font.
            lines = data.rstrip('/').split('/')
            m = Image.new('RGB', (len(lines[0]), len(lines)))
            m.putdata([tuple((ord(d) - 0xE100 >> s & 7) * 255 // 7 for s in (6, 3, 0)) for line in lines for d in line])
            screen.paste(m.resize((round(28.8 * turn * m.width * ZOOM), round(28.8 * turn * m.height * ZOOM)), Image.NEAREST), (round(x), round(y)))
            continue
        if kind == 'TEXT':
            font = ImageFont.load_default(28.8 * turn * ZOOM * 0.8)
            ImageDraw.Draw(screen).text((x, y), data, font=font, fill=(r, g, b), anchor={'LEFT': 'la', 'CENTER': 'ma', 'RIGHT': 'ra'}[align])
            continue
        m = shape(data, round(w), round(h))
        if abs(turn) > 1e-3:
            m = m.rotate(-math.degrees(turn), expand=True, resample=Image.BICUBIC)
        m = m.resize((max(1, m.width // 4), max(1, m.height // 4)), Image.LANCZOS)
        at = (round(x - m.width / 2), round(y - m.height / 2))
        # The colours are premultiplied.
        back = screen.crop((at[0], at[1], at[0] + m.width, at[1] + m.height))
        solid = Image.merge('RGB', [m.point(lambda v, c=c: v * c // 255) for c in (r, g, b)])
        rest = m.point(lambda v: 255 - v * a // 255)
        screen.paste(ImageChops.add(ImageChops.multiply(back, Image.merge('RGB', [rest] * 3)), solid), at)
    screen.save(path.with_suffix('.png'))
