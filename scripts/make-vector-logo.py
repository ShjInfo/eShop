#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Build vector logo deliverables for 街商汇.

Inputs : docs/brand/outline-cn.json, outline-en.json (glyph outlines)
Outputs: img/logo-vector/*.svg, *.pdf, *.eps

The text is converted to outlines; no fonts are embedded or required.
"""
from __future__ import annotations

import json
import math
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "img" / "logo-vector"
OUT.mkdir(parents=True, exist_ok=True)

CN = json.loads((ROOT / "docs/brand/outline-cn.json").read_text(encoding="utf-8-sig"))
EN = json.loads((ROOT / "docs/brand/outline-en.json").read_text(encoding="utf-8-sig"))
TAG = json.loads((ROOT / "docs/brand/outline-tagline.json").read_text(encoding="utf-8-sig"))

GREEN = "#14532D"
GREEN_DARK = "#0F3D22"
CREAM = "#FFF8ED"
TERRA = "#C84032"
GRID = "#2C6441"
RING = "#6B9074"
NODE_LINE = "#74977C"
WHITE = "#FFFFFF"
LIGHT_MUTED = "#D1D5DB"
DARK_BG = "#141414"

MM = 72 / 25.4  # points per millimetre
K = 0.5522847498307936


# ---------------------------------------------------------------- path builders
def rounded_rect(x, y, w, h, r):
    r = min(r, w / 2, h / 2)
    c = r * K
    return [
        ("M", x + r, y),
        ("L", x + w - r, y),
        ("C", x + w - r + c, y, x + w, y + r - c, x + w, y + r),
        ("L", x + w, y + h - r),
        ("C", x + w, y + h - r + c, x + w - r + c, y + h, x + w - r, y + h),
        ("L", x + r, y + h),
        ("C", x + r - c, y + h, x, y + h - r + c, x, y + h - r),
        ("L", x, y + r),
        ("C", x, y + r - c, x + r - c, y, x + r, y),
        ("Z",),
    ]


def circle(cx, cy, r):
    c = r * K
    return [
        ("M", cx + r, cy),
        ("C", cx + r, cy + c, cx + c, cy + r, cx, cy + r),
        ("C", cx - c, cy + r, cx - r, cy + c, cx - r, cy),
        ("C", cx - r, cy - c, cx - c, cy - r, cx, cy - r),
        ("C", cx + c, cy - r, cx + r, cy - c, cx + r, cy),
        ("Z",),
    ]


def polygon(points):
    cmds = [("M", points[0][0], points[0][1])]
    cmds += [("L", x, y) for x, y in points[1:]]
    cmds.append(("Z",))
    return cmds


def line(points):
    return [("M", points[0][0], points[0][1])] + [("L", x, y) for x, y in points[1:]]


def half_circle_down(cx, y, r):
    c = r * K
    return [
        ("M", cx - r, y),
        ("C", cx - r, y + c, cx - c, y + r, cx, y + r),
        ("C", cx + c, y + r, cx + r, y + c, cx + r, y),
        ("Z",),
    ]


def transform(cmds, tx=0.0, ty=0.0, s=1.0):
    out = []
    for c in cmds:
        if c[0] == "Z":
            out.append(("Z",))
        elif c[0] in ("M", "L"):
            out.append((c[0], tx + c[1] * s, ty + c[2] * s))
        else:  # C
            out.append((
                "C",
                tx + c[1] * s, ty + c[2] * s,
                tx + c[3] * s, ty + c[4] * s,
                tx + c[5] * s, ty + c[6] * s,
            ))
    return out


def fill(cmds, color):
    return ("fill", cmds, color)


def stroke(cmds, color, width):
    return ("stroke", cmds, color, width)


# ---------------------------------------------------------------- brand mark
def mark_ops(full_bleed=False, grid=True, nodes=True):
    ops = []
    if full_bleed:
        ops.append(fill(rounded_rect(0, 0, 1024, 1024, 0), GREEN))
        cx, cy, r = 512.0, 430.0, 256.0
    else:
        ops.append(fill(rounded_rect(35.84, 35.84, 952.32, 952.32, 225.28), GREEN))
        ops.append(stroke(rounded_rect(87.04, 87.04, 849.92, 849.92, 184.32), RING, 5.12))
        cx, cy, r = 512.0, 440.32, 225.28

    if grid:
        for p in (256, 512, 768):
            ops.append(stroke(line([(p, 35.84), (p, 988.16)]), GRID, 6.8))
            ops.append(stroke(line([(35.84, p), (988.16, p)]), GRID, 6.8))

    if nodes:
        node_r = 24.58
        for nx, ny in ((cx, 174.08), (225.28, 757.76), (798.72, 757.76)):
            ops.append(stroke(line([(nx, ny), (cx, cy)]), NODE_LINE, 4.65))
            ops.append(fill(circle(nx, ny, node_r), CREAM))

    # Pin body
    ops.append(fill(circle(cx, cy, r), CREAM))
    tail = 1.62 if full_bleed else 1.65
    ops.append(fill(polygon([
        (cx - r + 15.36, cy + r / 3),
        (cx + r - 15.36, cy + r / 3),
        (cx, cy + r * tail),
    ]), CREAM))

    # Shop inside the pin
    ir = r * 0.64
    ops.append(fill(circle(cx, cy, ir), GREEN))
    aw = r * 0.94
    ah = r * 0.30
    atop = cy - r * 0.32
    ops.append(fill(rounded_rect(cx - aw / 2, atop, aw, ah, ah / 3), TERRA))
    sw = aw / 6
    for i in range(3):
        scx = cx - aw / 2 + sw + i * 2 * sw
        ops.append(fill(half_circle_down(scx, atop + ah, sw), TERRA))

    bw = r * 0.70
    bh = r * 0.42
    btop = cy + r * 0.02
    ops.append(fill(rounded_rect(cx - bw / 2, btop, bw, bh, r * 0.05), CREAM))
    dw = bw * 0.38
    dh = bh * 0.80
    ops.append(fill(rounded_rect(cx - dw / 2, btop + bh - dh, dw, dh, 0), GREEN_DARK))
    ops.append(fill(circle(cx + dw * 0.28, btop + bh - dh * 0.45, max(3.0, r * 0.022)), TERRA))
    return ops


def text_ops(outline, x, y, size, color):
    s = size / outline["height"]
    tx = x - outline["minX"] * s
    ty = y - outline["minY"] * s
    cmds = []
    for c in outline["commands"]:
        if c[0] == "Z":
            cmds.append(("Z",))
        elif c[0] in ("M", "L"):
            cmds.append((c[0], tx + c[1] * s, ty + c[2] * s))
        else:
            cmds.append((
                "C",
                tx + c[1] * s, ty + c[2] * s,
                tx + c[3] * s, ty + c[4] * s,
                tx + c[5] * s, ty + c[6] * s,
            ))
    return fill(cmds, color)


def horizontal_ops(light=False):
    ops = []
    for op in mark_ops():
        if op[0] == "fill":
            ops.append(fill(transform(op[1], 8, 30, 280 / 1024), op[2]))
        else:
            ops.append(stroke(transform(op[1], 8, 30, 280 / 1024), op[2], op[3] * 280 / 1024))
    ops.append(text_ops(CN, 320, 47, 150, WHITE if light else GREEN))
    ops.append(text_ops(TAG, 324, 220, 30, LIGHT_MUTED if light else "#4B5563"))
    return ops


# ---------------------------------------------------------------- renderers
def svg_path(cmds):
    parts = []
    for c in cmds:
        if c[0] == "Z":
            parts.append("Z")
        elif c[0] in ("M", "L"):
            parts.append(f"{c[0]}{c[1]:.3f} {c[2]:.3f}")
        else:
            parts.append(
                f"C{c[1]:.3f} {c[2]:.3f} {c[3]:.3f} {c[4]:.3f} {c[5]:.3f} {c[6]:.3f}"
            )
    return " ".join(parts)


def render_svg(ops, view_w, view_h, width_mm, title):
    height_mm = width_mm * view_h / view_w
    lines = [
        '<?xml version="1.0" encoding="UTF-8"?>',
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{width_mm:.3f}mm" height="{height_mm:.3f}mm" '
        f'viewBox="0 0 {view_w} {view_h}" role="img" aria-label="{title}">',
        f"  <title>{title}</title>",
        '  <g shape-rendering="geometricPrecision">',
    ]
    for op in ops:
        if op[0] == "fill":
            lines.append(f'    <path d="{svg_path(op[1])}" fill="{op[2]}" fill-rule="evenodd"/>')
        else:
            lines.append(
                f'    <path d="{svg_path(op[1])}" fill="none" stroke="{op[2]}" '
                f'stroke-width="{op[3]:.3f}" stroke-linecap="round" stroke-linejoin="round"/>'
            )
    lines += ["  </g>", "</svg>", ""]
    return "\n".join(lines)


def pdf_path(cmds, sx, sy, h):
    parts = []
    for c in cmds:
        if c[0] == "Z":
            parts.append("h")
        elif c[0] in ("M", "L"):
            parts.append(f"{c[1]*sx:.3f} {h - c[2]*sy:.3f} {c[0].lower()}")
        else:
            parts.append(
                f"{c[1]*sx:.3f} {h - c[2]*sy:.3f} "
                f"{c[3]*sx:.3f} {h - c[4]*sy:.3f} "
                f"{c[5]*sx:.3f} {h - c[6]*sy:.3f} c"
            )
    return " ".join(parts)


def rgb(hex_color):
    h = hex_color.lstrip("#")
    return tuple(int(h[i:i + 2], 16) / 255 for i in (0, 2, 4))


def pdf_content(ops, view_w, view_h, page_w, page_h):
    sx = page_w / view_w
    sy = page_h / view_h
    lines = ["q", "1 J 1 j"]
    for op in ops:
        if op[0] == "fill":
            r, g, b = rgb(op[2])
            lines.append(f"{r:.4f} {g:.4f} {b:.4f} rg")
            lines.append(pdf_path(op[1], sx, sy, page_h) + " f*")
        else:
            r, g, b = rgb(op[2])
            lines.append(f"{r:.4f} {g:.4f} {b:.4f} RG")
            lines.append(f"{op[3]*sx:.3f} w")
            lines.append(pdf_path(op[1], sx, sy, page_h) + " S")
    lines.append("Q")
    return "\n".join(lines).encode("ascii")


def build_pdf(pages, path):
    objects = []
    # 1 catalog, 2 pages, then page/content pairs
    page_ids = []
    next_id = 3
    for _ in pages:
        page_ids.append(next_id)
        next_id += 2

    objects.append((1, b"<< /Type /Catalog /Pages 2 0 R >>"))
    kids = " ".join(f"{pid} 0 R" for pid in page_ids)
    objects.append((2, f"<< /Type /Pages /Kids [{kids}] /Count {len(pages)} >>".encode("ascii")))

    for idx, (view_w, view_h, page_w, page_h, content, _title) in enumerate(pages):
        pid = page_ids[idx]
        cid = pid + 1
        page = (
            f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {page_w:.3f} {page_h:.3f}] "
            f"/Resources << >> /Contents {cid} 0 R >>"
        ).encode("ascii")
        objects.append((pid, page))
        objects.append((cid, b"<< /Length " + str(len(content)).encode() + b" >>\nstream\n" + content + b"\nendstream"))

    objects.sort(key=lambda x: x[0])
    out = bytearray(b"%PDF-1.4\n%\xe2\xe3\xcf\xd3\n")
    offsets = {}
    for oid, body in objects:
        offsets[oid] = len(out)
        out += f"{oid} 0 obj\n".encode("ascii") + body + b"\nendobj\n"
    xref = len(out)
    size = max(offsets) + 1
    out += f"xref\n0 {size}\n".encode("ascii")
    out += b"0000000000 65535 f \n"
    for oid in range(1, size):
        out += f"{offsets.get(oid, 0):010d} 00000 n \n".encode("ascii")
    out += (
        f"trailer\n<< /Size {size} /Root 1 0 R /Producer (Jieshanghui vector logo) >>\n"
        f"startxref\n{xref}\n%%EOF\n"
    ).encode("ascii")
    path.write_bytes(out)


def eps_content(ops, view_w, view_h, page_w, page_h):
    sx = page_w / view_w
    sy = page_h / view_h
    lines = [
        "%!PS-Adobe-3.0 EPSF-3.0",
        "%%Creator: Jieshanghui brand",
        "%%Title: Jieshanghui logo",
        "%%Pages: 1",
        f"%%BoundingBox: 0 0 {math.ceil(page_w)} {math.ceil(page_h)}",
        f"%%HiResBoundingBox: 0 0 {page_w:.3f} {page_h:.3f}",
        "%%EndComments",
        "%%BeginProlog",
        "%%EndProlog",
        "%%Page: 1 1",
        "1 setlinejoin",
        "1 setlinecap",
    ]
    for op in ops:
        if op[0] == "fill":
            r, g, b = rgb(op[2])
            lines.append(f"{r:.4f} {g:.4f} {b:.4f} setrgbcolor")
            lines.append("newpath")
            for c in op[1]:
                if c[0] == "Z":
                    lines.append("closepath")
                elif c[0] in ("M", "L"):
                    op_name = "moveto" if c[0] == "M" else "lineto"
                    lines.append(f"{c[1]*sx:.3f} {page_h - c[2]*sy:.3f} {op_name}")
                else:
                    lines.append(
                        f"{c[1]*sx:.3f} {page_h - c[2]*sy:.3f} "
                        f"{c[3]*sx:.3f} {page_h - c[4]*sy:.3f} "
                        f"{c[5]*sx:.3f} {page_h - c[6]*sy:.3f} curveto"
                    )
            lines.append("eofill")
        else:
            r, g, b = rgb(op[2])
            lines.append(f"{r:.4f} {g:.4f} {b:.4f} setrgbcolor")
            lines.append(f"{op[3]*sx:.3f} setlinewidth")
            lines.append("newpath")
            for c in op[1]:
                if c[0] == "Z":
                    lines.append("closepath")
                elif c[0] in ("M", "L"):
                    op_name = "moveto" if c[0] == "M" else "lineto"
                    lines.append(f"{c[1]*sx:.3f} {page_h - c[2]*sy:.3f} {op_name}")
                else:
                    lines.append(
                        f"{c[1]*sx:.3f} {page_h - c[2]*sy:.3f} "
                        f"{c[3]*sx:.3f} {page_h - c[4]*sy:.3f} "
                        f"{c[5]*sx:.3f} {page_h - c[6]*sy:.3f} curveto"
                    )
            lines.append("stroke")
    lines += ["showpage", "%%Trailer", "%%EOF", ""]
    return "\n".join(lines)


def write(name, data):
    p = OUT / name
    p.write_bytes(data.encode("utf-8") if isinstance(data, str) else data)
    print(p.relative_to(ROOT))


def main():
    mark = mark_ops()
    icon = mark_ops(full_bleed=True, grid=False, nodes=False)
    hor = horizontal_ops(False)
    hor_light = horizontal_ops(True)

    write("街商汇-logo-mark.svg", render_svg(mark, 1024, 1024, 100, "街商汇"))
    write("街商汇-logo-horizontal.svg", render_svg(hor, 940, 340, 240, "街商汇"))
    write("街商汇-logo-horizontal-light.svg", render_svg(hor_light, 940, 340, 240, "街商汇"))
    write("街商汇-app-icon.svg", render_svg(icon, 1024, 1024, 100, "街商汇"))

    # EPS: points, exact artboard size
    for name, ops, vw, vh, width_mm in (
        ("街商汇-logo-mark.eps", mark, 1024, 1024, 100),
        ("街商汇-logo-horizontal.eps", hor, 940, 340, 240),
        ("街商汇-logo-horizontal-light.eps", hor_light, 940, 340, 240),
        ("街商汇-app-icon.eps", icon, 1024, 1024, 100),
    ):
        w_pt = width_mm * MM
        h_pt = w_pt * vh / vw
        write(name, eps_content(ops, vw, vh, w_pt, h_pt))

    # Multi-page PDF: horizontal, mark, icon, light-on-dark preview.
    hm_w = 240 * MM
    hm_h = hm_w * 340 / 940
    mk_w = 100 * MM
    mk_h = mk_w
    pages = [
        (940, 340, hm_w, hm_h, pdf_content(hor, 940, 340, hm_w, hm_h), "horizontal"),
        (1024, 1024, mk_w, mk_h, pdf_content(mark, 1024, 1024, mk_w, mk_h), "mark"),
        (1024, 1024, mk_w, mk_h, pdf_content(icon, 1024, 1024, mk_w, mk_h), "icon"),
        (940, 340, hm_w, hm_h,
         pdf_content([fill(rounded_rect(0, 0, 940, 340, 0), DARK_BG)] + hor_light, 940, 340, hm_w, hm_h),
         "horizontal-light"),
    ]
    build_pdf(pages, OUT / "街商汇-logo-vector.pdf")
    print((OUT / "街商汇-logo-vector.pdf").relative_to(ROOT))


if __name__ == "__main__":
    main()
