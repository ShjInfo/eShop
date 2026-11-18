#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Draw logo concepts for 街商汇.

Outputs to img/logo-concepts/. Run:
    python scripts/logo-concepts.py
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "img" / "logo-concepts"
OUT.mkdir(parents=True, exist_ok=True)

GREEN = (20, 83, 45, 255)
GREEN_2 = (15, 61, 34, 255)
CREAM = (255, 248, 237, 255)
TERRA = (200, 64, 50, 255)
TERRA_2 = (224, 122, 63, 255)
WHITE = (255, 255, 255, 255)
INK = (31, 41, 55, 255)
MUTED = (75, 85, 99, 255)

FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"
FONT_REG = r"C:\Windows\Fonts\msyh.ttc"


def font(size, bold=True):
    return ImageFont.truetype(FONT_BOLD if bold else FONT_REG, size, index=0)


def tile(size=1200):
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    m = int(size * 0.035)
    d.rounded_rectangle((m, m, size - m, size - m), radius=int(size * 0.22), fill=GREEN)
    r = int(size * 0.085)
    d.rounded_rectangle((r, r, size - r, size - r), radius=int(size * 0.18),
                        outline=(255, 248, 237, 95), width=max(2, int(size * 0.005)))
    return img


def street_grid(img, size):
    layer = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    for p in (0.25, 0.5, 0.75):
        x = int(size * p)
        d.rectangle((x - 4, 0, x + 4, size), fill=(255, 248, 237, 26))
        d.rectangle((0, x - 4, size, x + 4), fill=(255, 248, 237, 26))
    mask = Image.new("L", (size, size), 0)
    md = ImageDraw.Draw(mask)
    m = int(size * 0.035)
    md.rounded_rectangle((m, m, size - m, size - m), radius=int(size * 0.22), fill=255)
    img.alpha_composite(Image.composite(layer, Image.new("RGBA", (size, size), (0, 0, 0, 0)), mask))


def awning(d, cx, top, width, height, color=TERRA):
    """A three-scallop shop canopy."""
    x0 = cx - width // 2
    x1 = cx + width // 2
    d.rounded_rectangle((x0, top, x1, top + height), radius=height // 3, fill=color)
    r = width // 6
    for i in range(3):
        sc = x0 + r + i * 2 * r
        d.pieslice((sc - r, top + height - r, sc + r, top + height + r), 0, 180, fill=color)


def concept_pin(size=1200):
    """C: a location pin whose interior is a street-corner shop."""
    img = tile(size)
    street_grid(img, size)
    cx, cy = size // 2, int(size * 0.43)
    r = int(size * 0.22)

    # Convergence: three shop nodes around the pin, lines to the hub.
    layer = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    nodes = [(cx, int(size * 0.17)), (int(size * 0.22), int(size * 0.74)),
             (int(size * 0.78), int(size * 0.74))]
    for nx, ny in nodes:
        d.line((nx, ny, cx, cy), fill=(255, 248, 237, 105), width=max(3, size // 220))
        d.ellipse((nx - size // 42, ny - size // 42, nx + size // 42, ny + size // 42), fill=CREAM)
    img.alpha_composite(layer)

    # Pin body: circle + tapered tail.
    pin = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    pd = ImageDraw.Draw(pin)
    pd.ellipse((cx - r, cy - r, cx + r, cy + r), fill=CREAM)
    pd.polygon([(cx - r + 18, cy + r // 3), (cx + r - 18, cy + r // 3), (cx, cy + int(r * 1.65))], fill=CREAM)
    # Inner shop window (green), then the shopfront.
    ir = int(r * 0.64)
    pd.ellipse((cx - ir, cy - ir, cx + ir, cy + ir), fill=GREEN)
    awning(pd, cx, cy - int(r * 0.30), int(r * 0.92), int(r * 0.28), TERRA)
    body_w, body_h = int(r * 0.70), int(r * 0.42)
    pd.rounded_rectangle((cx - body_w // 2, cy + int(r * 0.03),
                          cx + body_w // 2, cy + int(r * 0.03) + body_h),
                         radius=max(4, int(r * 0.05)), fill=CREAM)
    door_w, door_h = int(body_w * 0.40), int(body_h * 0.78)
    pd.rectangle((cx - door_w // 2, cy + int(r * 0.03) + body_h - door_h,
                  cx + door_w // 2, cy + int(r * 0.03) + body_h), fill=GREEN)
    pd.ellipse((cx + door_w // 2 - max(4, r // 30) - 4, cy + int(r * 0.10) + door_h // 2,
                cx + door_w // 2 - 4, cy + int(r * 0.10) + door_h // 2 + max(4, r // 30)),
               fill=TERRA)
    img.alpha_composite(pin)
    return img.resize((size // 2, size // 2), Image.LANCZOS)


def concept_corner(size=1200):
    """A: a cream map block with a street corner and one shop."""
    img = tile(size)
    cx = cy = size // 2
    r = int(size * 0.34)
    d = ImageDraw.Draw(img)
    d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=CREAM)

    # Green streets clipped to the cream circle.
    street = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    sd = ImageDraw.Draw(street)
    sd.rectangle((cx - 42, cy - r, cx + 42, cy + r), fill=GREEN)
    sd.rectangle((cx - r, cy + 40, cx + r, cy + 124), fill=GREEN)
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).ellipse((cx - r, cy - r, cx + r, cy + r), fill=255)
    img.alpha_composite(Image.composite(street, Image.new("RGBA", (size, size), (0, 0, 0, 0)), mask))

    # Shop on the corner.
    awning(d, cx, cy - 210, 360, 96, TERRA)
    d.rounded_rectangle((cx - 150, cy - 120, cx + 150, cy + 30), radius=18, fill=GREEN_2)
    d.rectangle((cx - 45, cy - 40, cx + 45, cy + 30), fill=CREAM)
    d.rectangle((cx - 120, cy - 95, cx - 70, cy - 45), fill=CREAM)
    d.rectangle((cx + 70, cy - 95, cx + 120, cy - 45), fill=CREAM)

    # Street-end shop nodes.
    for nx, ny in ((cx, cy - r + 55), (cx - r + 55, cy + 82), (cx + r - 55, cy + 82)):
        d.ellipse((nx - 26, ny - 26, nx + 26, ny + 26), fill=TERRA)
    return img.resize((size // 2, size // 2), Image.LANCZOS)


def horizontal(mark, text_color=GREEN, sub_color=MUTED):
    w, h = 1500, 520
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    m = mark.resize((440, 440), Image.LANCZOS)
    img.alpha_composite(m, (10, 40))
    d = ImageDraw.Draw(img)
    d.text((500, 190), "街商汇", font=font(170), fill=text_color, anchor="lm")
    d.text((506, 330), "JIESHANGHUI  LOCAL MARKET", font=font(34, False), fill=sub_color, anchor="lm")
    bbox = img.getbbox()
    return img.crop((max(0, bbox[0] - 10), max(0, bbox[1] - 10),
                     min(img.width, bbox[2] + 10), min(img.height, bbox[3] + 10)))


def board(mark, name, caption):
    w, h = 1400, 760
    img = Image.new("RGBA", (w, h), CREAM)
    d = ImageDraw.Draw(img)
    lock = horizontal(mark)
    lock.thumbnail((1150, 470), Image.LANCZOS)
    img.alpha_composite(lock, ((w - lock.width) // 2, 70))
    d.text((70, 620), name, font=font(46), fill=GREEN)
    d.text((70, 682), caption, font=font(26, False), fill=MUTED)
    img.convert("RGB").save(OUT / f"{name}.png", quality=95)
    print(OUT / f"{name}.png")


if __name__ == "__main__":
    pin = concept_pin()
    corner = concept_corner()
    pin.resize((360, 360), Image.LANCZOS).save(OUT / "mark-pin.png")
    corner.resize((360, 360), Image.LANCZOS).save(OUT / "mark-corner.png")
    board(pin, "A-定位门头", "地图定位 + 街边门头 + 三店汇聚")
    board(corner, "B-街角店铺", "街区地图 + 街角店铺 + 到店节点")
