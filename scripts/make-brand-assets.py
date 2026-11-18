#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Generate 街商汇 brand assets.

The mark combines four functional ideas:
  * a location pin        -> geography-first / nearby shops
  * a shop awning + door  -> stores are the platform's customers
  * three linked nodes    -> merchants gathering into one street hub (汇)
  * a street grid         -> the street/block as the operating unit

Run from the repository root:
    python scripts/make-brand-assets.py
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
FONT_BOLD = r"C:\Windows\Fonts\msyhbd.ttc"
FONT_REG = r"C:\Windows\Fonts\msyh.ttc"

GREEN = (20, 83, 45, 255)
GREEN_DARK = (15, 61, 34, 255)
CREAM = (255, 248, 237, 255)
TERRA = (200, 64, 50, 255)
WHITE = (255, 255, 255, 255)
INK = (31, 41, 55, 255)
MUTED = (75, 85, 99, 255)
LIGHT_MUTED = (209, 213, 219, 255)


def font(size: int, bold: bool = True) -> ImageFont.FreeTypeFont:
    return ImageFont.truetype(FONT_BOLD if bold else FONT_REG, size, index=0)


def trim(img: Image.Image, pad: int = 8) -> Image.Image:
    bbox = img.getbbox()
    if not bbox:
        return img
    left, top, right, bottom = bbox
    return img.crop(
        (
            max(0, left - pad),
            max(0, top - pad),
            min(img.width, right + pad),
            min(img.height, bottom + pad),
        )
    )


def awning(d: ImageDraw.ImageDraw, cx: int, top: int, width: int, height: int):
    """Three-scallop shop canopy."""
    x0 = cx - width // 2
    x1 = cx + width // 2
    d.rounded_rectangle((x0, top, x1, top + height), radius=height // 3, fill=TERRA)
    r = width // 6
    for i in range(3):
        sc = x0 + r + i * 2 * r
        d.pieslice((sc - r, top + height - r, sc + r, top + height + r), 0, 180, fill=TERRA)


def draw_mark(size: int = 1024, *, rounded: bool = True, grid: bool = True, nodes: bool = True) -> Image.Image:
    scale = 4
    w = size * scale
    img = Image.new("RGBA", (w, w), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    if rounded:
        m = int(w * 0.035)
        d.rounded_rectangle((m, m, w - m, w - m), radius=int(w * 0.22), fill=GREEN)
        r = int(w * 0.085)
        d.rounded_rectangle(
            (r, r, w - r, w - r),
            radius=int(w * 0.18),
            outline=(255, 248, 237, 95),
            width=max(2, int(w * 0.005)),
        )
    else:
        d.rectangle((0, 0, w, w), fill=GREEN)

    # Street grid: a quiet map layer, clipped to the tile.
    if grid:
        layer = Image.new("RGBA", (w, w), (0, 0, 0, 0))
        ld = ImageDraw.Draw(layer)
        for p in (0.25, 0.5, 0.75):
            x = int(w * p)
            ld.rectangle((x - max(2, w // 300), 0, x + max(2, w // 300), w), fill=(255, 248, 237, 26))
            ld.rectangle((0, x - max(2, w // 300), w, x + max(2, w // 300)), fill=(255, 248, 237, 26))
        mask = Image.new("L", (w, w), 0)
        md = ImageDraw.Draw(mask)
        if rounded:
            m = int(w * 0.035)
            md.rounded_rectangle((m, m, w - m, w - m), radius=int(w * 0.22), fill=255)
        else:
            md.rectangle((0, 0, w, w), fill=255)
        img.alpha_composite(Image.composite(layer, Image.new("RGBA", (w, w), (0, 0, 0, 0)), mask))

    cx, cy = w // 2, int(w * 0.43)
    r = int(w * 0.22)

    # Three shop nodes feed the hub: the "汇" of merchants.
    if nodes:
        layer = Image.new("RGBA", (w, w), (0, 0, 0, 0))
        nd = ImageDraw.Draw(layer)
        for nx, ny in ((cx, int(w * 0.17)), (int(w * 0.22), int(w * 0.74)), (int(w * 0.78), int(w * 0.74))):
            nd.line((nx, ny, cx, cy), fill=(255, 248, 237, 105), width=max(3, w // 220))
            rad = max(4, int(w * 0.024))
            nd.ellipse((nx - rad, ny - rad, nx + rad, ny + rad), fill=CREAM)
        img.alpha_composite(layer)

    # Pin: circle + tapered tail.
    d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=CREAM)
    d.polygon(
        [(cx - r + int(w * 0.015), cy + r // 3), (cx + r - int(w * 0.015), cy + r // 3), (cx, cy + int(r * 1.65))],
        fill=CREAM,
    )

    # Shop window inside the pin.
    ir = int(r * 0.64)
    d.ellipse((cx - ir, cy - ir, cx + ir, cy + ir), fill=GREEN)
    awning(d, cx, cy - int(r * 0.32), int(r * 0.94), int(r * 0.30))
    body_w, body_h = int(r * 0.70), int(r * 0.42)
    body_top = cy + int(r * 0.02)
    d.rounded_rectangle(
        (cx - body_w // 2, body_top, cx + body_w // 2, body_top + body_h),
        radius=max(4, int(r * 0.05)),
        fill=CREAM,
    )
    door_w, door_h = int(body_w * 0.38), int(body_h * 0.80)
    d.rectangle(
        (cx - door_w // 2, body_top + body_h - door_h, cx + door_w // 2, body_top + body_h),
        fill=GREEN_DARK,
    )
    knob = max(3, int(r * 0.025))
    d.ellipse(
        (cx + door_w // 2 - knob * 2 - knob, body_top + body_h - door_h + door_h // 2 - knob,
         cx + door_w // 2 - knob, body_top + body_h - door_h + door_h // 2 + knob),
        fill=TERRA,
    )

    return img.resize((size, size), Image.LANCZOS)


def horizontal(mark: Image.Image, *, light: bool = False) -> Image.Image:
    w, h = 1400, 340
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    img.alpha_composite(mark.resize((280, 280), Image.LANCZOS), (8, 30))

    d = ImageDraw.Draw(img)
    title_color = WHITE if light else GREEN
    sub_color = LIGHT_MUTED if light else MUTED
    d.text((320, 122), "街商汇", font=font(150), fill=title_color, anchor="lm")
    d.text((324, 235), "JIESHANGHUI  LOCAL MARKET", font=font(30, False), fill=sub_color, anchor="lm")
    return trim(img)


def splash() -> Image.Image:
    w, h = 1000, 320
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    img.alpha_composite(draw_mark(260).resize((260, 260), Image.LANCZOS), (8, 30))
    d = ImageDraw.Draw(img)
    d.text((300, 118), "街商汇", font=font(140), fill=GREEN, anchor="lm")
    d.text((304, 226), "JIESHANGHUI  LOCAL MARKET", font=font(28, False), fill=MUTED, anchor="lm")
    return trim(img)


def app_icon_foreground(size: int = 456) -> Image.Image:
    """Pin + shop only; the icon background supplies the green field."""
    scale = 4
    w = size * scale
    img = Image.new("RGBA", (w, w), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    cx, cy = w // 2, int(w * 0.42)
    r = int(w * 0.25)
    d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=CREAM)
    d.polygon(
        [(cx - r + int(w * 0.015), cy + r // 3), (cx + r - int(w * 0.015), cy + r // 3), (cx, cy + int(r * 1.62))],
        fill=CREAM,
    )
    ir = int(r * 0.64)
    d.ellipse((cx - ir, cy - ir, cx + ir, cy + ir), fill=GREEN)
    awning(d, cx, cy - int(r * 0.32), int(r * 0.94), int(r * 0.30))
    body_w, body_h = int(r * 0.70), int(r * 0.42)
    body_top = cy + int(r * 0.02)
    d.rounded_rectangle((cx - body_w // 2, body_top, cx + body_w // 2, body_top + body_h),
                        radius=max(4, int(r * 0.05)), fill=CREAM)
    door_w, door_h = int(body_w * 0.38), int(body_h * 0.80)
    d.rectangle((cx - door_w // 2, body_top + body_h - door_h, cx + door_w // 2, body_top + body_h),
                fill=GREEN_DARK)
    return img.resize((size, size), Image.LANCZOS)


def write(img: Image.Image, path: Path, size: tuple[int, int] | None = None):
    path.parent.mkdir(parents=True, exist_ok=True)
    if size:
        img = img.resize(size, Image.LANCZOS)
    img.save(path, optimize=True)
    print(path.relative_to(ROOT))


def brand_sheet(dark: Image.Image, light: Image.Image, mark: Image.Image) -> Image.Image:
    w, h = 1600, 1100
    img = Image.new("RGBA", (w, h), CREAM)
    d = ImageDraw.Draw(img)

    d.text((80, 70), "BRAND MARK  /  2026", font=font(22, False), fill=MUTED)
    d.text((80, 110), "街商汇", font=font(62), fill=GREEN)
    d.text((80, 190), "街坊好店 · 一汇即达", font=font(26, False), fill=MUTED)

    main = dark.copy()
    main.thumbnail((760, 330), Image.LANCZOS)
    img.alpha_composite(main, (80, 270))

    # Dark-surface lockup
    card = Image.new("RGBA", (620, 300), (0, 0, 0, 0))
    cd = ImageDraw.Draw(card)
    cd.rounded_rectangle((0, 0, 620, 300), radius=28, fill=(20, 20, 20, 255))
    light_logo = light.copy()
    light_logo.thumbnail((560, 220), Image.LANCZOS)
    card.alpha_composite(light_logo, ((620 - light_logo.width) // 2, (300 - light_logo.height) // 2))
    img.alpha_composite(card, (900, 250))

    # Icon + favicon
    icon = mark.resize((150, 150), Image.LANCZOS)
    img.alpha_composite(icon, (900, 600))
    d.text((900, 760), "APP ICON", font=font(18, False), fill=MUTED)
    fav = mark.resize((72, 72), Image.LANCZOS)
    img.alpha_composite(fav, (1100, 620))
    d.text((1100, 705), "FAVICON", font=font(18, False), fill=MUTED)

    # Palette
    swatches = [("深绿", "#14532D", GREEN), ("陶红", "#C84032", TERRA), ("米白", "#FFF8ED", CREAM)]
    x = 80
    for name, hexv, color in swatches:
        d.rounded_rectangle((x, 900, x + 74, 974), radius=14, fill=color,
                            outline=(209, 213, 219, 255), width=2)
        d.text((x, 990), name, font=font(20), fill=INK)
        d.text((x, 1018), hexv, font=font(17, False), fill=MUTED)
        x += 180

    # Rationale
    lines = [
        ("定位针", "地理优先，附近店铺是第一入口"),
        ("门头", "店铺是平台客户，有独立主页与经营"),
        ("三节点汇聚", "街坊多店共享共建，汇成一条街"),
        ("街道网格 · 方章", "街道是运营单元，也是店铺的数字门牌"),
    ]
    y = 830
    for title, body in lines:
        d.text((640, y), "·", font=font(26), fill=TERRA)
        d.text((668, y), title, font=font(23), fill=GREEN)
        d.text((980, y), body, font=font(21, False), fill=INK)
        y += 46

    d.text((80, 1060), "技术支持：兴城市山海经信息技术有限公司", font=font(170 // 10, False), fill=MUTED)
    return img


def main():
    dark = horizontal(draw_mark(1024), light=False)
    light = horizontal(draw_mark(1024), light=True)
    square = draw_mark(512)
    icon_fg = app_icon_foreground(456)

    # Web storefront
    write(dark, ROOT / "src/WebApp/wwwroot/images/logo-header.png")
    write(light, ROOT / "src/WebApp/wwwroot/images/logo-footer.png")
    write(square, ROOT / "src/WebApp/wwwroot/favicon.png", (256, 256))
    write(square, ROOT / "src/WebApp/wwwroot/images/favicon.png", (256, 256))
    square.save(ROOT / "src/WebApp/wwwroot/favicon.ico", format="ICO", sizes=[(16, 16), (32, 32), (48, 48), (64, 64)])

    # Identity browser pages
    write(dark, ROOT / "src/Identity.API/wwwroot/images/logo-header.png")
    write(light, ROOT / "src/Identity.API/wwwroot/images/logo-footer.png")
    write(square, ROOT / "src/Identity.API/wwwroot/favicon.png", (256, 256))
    square.save(ROOT / "src/Identity.API/wwwroot/favicon.ico", format="ICO", sizes=[(16, 16), (32, 32), (48, 48), (64, 64)])

    # Hybrid app
    write(dark, ROOT / "src/HybridApp/wwwroot/images/logo-header.png")
    write(light, ROOT / "src/HybridApp/wwwroot/images/logo-footer.png")
    write(square, ROOT / "src/HybridApp/wwwroot/favicon.png", (256, 256))
    square.save(ROOT / "src/HybridApp/wwwroot/favicon.ico", format="ICO", sizes=[(16, 16), (32, 32), (48, 48), (64, 64)])

    # MAUI platform mark used by the login header and the catalog top bar.
    write(square, ROOT / "src/ClientApp/Resources/Images/jieshanghui_catalog.png", (512, 512))

    # MAUI icon foreground / splash
    write(icon_fg, ROOT / "src/ClientApp/Resources/AppIcon/appiconfg.png")
    write(splash(), ROOT / "src/ClientApp/Resources/Splash/splash.png")
    write(icon_fg, ROOT / "src/HybridApp/Resources/AppIcon/appiconfg.png")
    write(splash(), ROOT / "src/HybridApp/Resources/Splash/splash.png")

    sheet = brand_sheet(dark, light, square)
    out = ROOT / "img" / "街商汇-logo方案.png"
    out.parent.mkdir(parents=True, exist_ok=True)
    sheet.convert("RGB").save(out, quality=95)
    print(out.relative_to(ROOT))


if __name__ == "__main__":
    main()
