#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Generate the 街商汇 startup splash poster (4:5) and install it into both apps."""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
MARK = ROOT / "src/WebApp/wwwroot/favicon.png"
OUT_PREVIEW = ROOT / "img/街商汇-splash海报.png"
OUT_LANDSCAPE_PREVIEW = ROOT / "img/街商汇-splash横版.png"
OUT_AND_CLIENT = ROOT / "src/ClientApp/Resources/Splash/splash_android.png"
OUT_AND_HYBRID = ROOT / "src/HybridApp/Resources/Splash/splash_android.png"
OUT_WIN_CLIENT = ROOT / "src/ClientApp/Resources/Splash/splash_windows.png"
OUT_WIN_HYBRID = ROOT / "src/HybridApp/Resources/Splash/splash_windows.png"

W, H = 1200, 1500
S = 2  # supersample

GREEN = (20, 83, 45, 255)
GREEN_DARK = (15, 61, 34, 255)
CREAM = (255, 248, 237, 255)
TERRA = (200, 64, 50, 255)
INK = (31, 41, 55, 255)
MUTED = (75, 85, 99, 255)
LIGHT = (232, 243, 236, 255)
GRID = (44, 100, 65, 42)
ROUTE = (20, 83, 45, 120)

FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"
FONT_REG = r"C:\Windows\Fonts\msyh.ttc"


def font(size, bold=True):
    return ImageFont.truetype(FONT_BOLD if bold else FONT_REG, size * S, index=0)


def dashed_line(d, p1, p2, color, width=4, dash=16, gap=12):
    x1, y1 = p1
    x2, y2 = p2
    dx, dy = x2 - x1, y2 - y1
    dist = (dx * dx + dy * dy) ** 0.5
    if dist == 0:
        return
    ux, uy = dx / dist, dy / dist
    t = 0
    while t < dist:
        e = min(t + dash, dist)
        d.line((x1 + ux * t, y1 + uy * t, x1 + ux * e, y1 + uy * e), fill=color, width=width)
        t = e + gap


def pin(d, cx, cy, r=26):
    d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=GREEN)
    d.polygon([(cx - r + 4, cy + r * 0.3), (cx + r - 4, cy + r * 0.3), (cx, cy + r * 1.55)], fill=GREEN)
    d.ellipse((cx - r * 0.38, cy - r * 0.38, cx + r * 0.38, cy + r * 0.38), fill=CREAM)


def label(d, x, y, text, size=24, fill=CREAM, color=GREEN):
    f = font(size)
    box = d.textbbox((0, 0), text, font=f)
    tw, th = box[2] - box[0], box[3] - box[1]
    pad_x, pad_y = 16 * S, 8 * S
    w, h = tw + pad_x * 2, th + pad_y * 2
    d.rounded_rectangle((x, y, x + w, y + h), radius=h / 2, fill=fill)
    d.text((x + w / 2, y + h / 2 - box[1] / 2), text, font=f, fill=color, anchor="mm")
    return w, h


def make_landscape():
    """Windows splash: wide 1240x600 canvas, content laid out horizontally."""
    w, h, s = 1240, 600, 2
    img = Image.new("RGBA", (w * s, h * s), CREAM)
    d = ImageDraw.Draw(img)

    for x in (310, 620, 930):
        d.rectangle((x * s - 2, 0, x * s + 2, h * s), fill=GRID)
    for y in (200, 400):
        d.rectangle((0, y * s - 2, w * s, y * s + 2), fill=GRID)

    route = [(170, 470), (430, 380), (700, 470), (990, 370)]
    for a, b in zip(route, route[1:]):
        dashed_line(d, (a[0] * s, a[1] * s), (b[0] * s, b[1] * s), (20, 83, 45, 55),
                    width=3 * s, dash=14 * s, gap=10 * s)
    for cx, cy in route:
        pin(d, cx * s, cy * s, 18 * s)

    mark = Image.open(MARK).convert("RGBA").resize((150 * s, 150 * s), Image.LANCZOS)
    img.alpha_composite(mark, (40 * s, 72 * s))

    d.text((210 * s, 76 * s), "街商汇", font=font(84), fill=GREEN, anchor="la")
    d.text((212 * s, 190 * s), "捷尚慧 · 快捷 时尚 智慧", font=font(22, False), fill=MUTED, anchor="la")

    d.rectangle((560 * s, 70 * s, 563 * s, 520 * s), fill=GREEN)

    d.text((610 * s, 95 * s), "街商汇——地图上的身边好店", font=font(34), fill=GREEN, anchor="la")
    d.text((612 * s, 158 * s), "地图找店、周边优惠、线上下单、到店导航", font=font(20, False), fill=MUTED, anchor="la")

    chips = ["地图找店", "周边优惠", "线上下单", "到店导航"]
    for i, text in enumerate(chips):
        x = 610 + i * 143
        d.rounded_rectangle((x * s, 220 * s, (x + 132) * s, 266 * s), radius=23 * s, fill=LIGHT)
        d.text(((x + 66) * s, 243 * s), text, font=font(17), fill=GREEN, anchor="mm")

    d.rectangle((0, 542 * s, w * s, h * s), fill=GREEN)
    d.text((w * s / 2, 571 * s), "街商汇  ·  捷尚慧", font=font(20), fill=CREAM, anchor="mm")

    return img.resize((w, h), Image.LANCZOS)


def main():
    img = Image.new("RGBA", (W * S, H * S), CREAM)
    d = ImageDraw.Draw(img)

    # Map grid
    for x in (300, 600, 900):
        d.rectangle((x * S - 2, 0, x * S + 2, H * S), fill=GRID)
    for y in (780, 1030, 1280):
        d.rectangle((0, y * S - 2, W * S, y * S + 2), fill=GRID)

    # Soft circle behind the mark
    d.ellipse((600 * S - 270 * S, 160 * S - 270 * S, 600 * S + 270 * S, 160 * S + 270 * S), fill=LIGHT)

    mark = Image.open(MARK).convert("RGBA").resize((190 * S, 190 * S), Image.LANCZOS)
    img.alpha_composite(mark, ((W // 2 - 95) * S, 75 * S))

    d.text((600 * S, 310 * S), "街商汇", font=font(120), fill=GREEN, anchor="ma")
    d.text((600 * S, 468 * S), "捷尚慧 · 快捷 时尚 智慧", font=font(34, False), fill=MUTED, anchor="ma")

    d.rectangle((180 * S, 545 * S, 1020 * S, 548 * S), fill=GREEN)

    d.text((600 * S, 592 * S), "街商汇——地图上的身边好店", font=font(56), fill=GREEN, anchor="ma")
    d.text((600 * S, 682 * S), "地图找店、周边优惠、线上下单、到店导航", font=font(36, False), fill=MUTED, anchor="ma")

    # Route + store pins
    pts = [(250, 1130), (470, 930), (735, 1080), (950, 870)]
    for a, b in zip(pts, pts[1:]):
        dashed_line(d, (a[0] * S, a[1] * S), (b[0] * S, b[1] * S), ROUTE, width=4 * S, dash=18 * S, gap=14 * S)
    for cx, cy in pts:
        pin(d, cx * S, cy * S, 30 * S)

    label(d, 105 * S, 1018 * S, "地图找店", 28)
    label(d, 385 * S, 815 * S, "周边优惠", 28)
    label(d, 700 * S, 1175 * S, "线上下单", 28)
    label(d, 905 * S, 760 * S, "到店导航", 28)

    # Bottom brand line
    d.rectangle((0, 1375 * S, W * S, H * S), fill=GREEN)
    d.text((600 * S, 1435 * S), "街商汇  ·  捷尚慧", font=font(28), fill=CREAM, anchor="mm")

    out = img.resize((W, H), Image.LANCZOS)
    OUT_PREVIEW.parent.mkdir(parents=True, exist_ok=True)
    out.save(OUT_PREVIEW, optimize=True)
    for path in (OUT_AND_CLIENT, OUT_AND_HYBRID):
        path.parent.mkdir(parents=True, exist_ok=True)
        out.save(path, optimize=True)

    landscape = make_landscape()
    landscape.save(OUT_LANDSCAPE_PREVIEW, optimize=True)
    for path in (OUT_WIN_CLIENT, OUT_WIN_HYBRID):
        landscape.save(path, optimize=True)

    print(OUT_PREVIEW)
    print(OUT_LANDSCAPE_PREVIEW)


if __name__ == "__main__":
    main()
