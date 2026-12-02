#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Build the user manual .docx from the Markdown source.

Usage:
    python docs/manual/build_manual.py
"""
from __future__ import annotations

import re
import sys
from pathlib import Path
from PIL import Image

from docx import Document
from docx.enum.section import WD_SECTION
from docx.enum.table import WD_TABLE_ALIGNMENT
from docx.enum.text import (
    WD_ALIGN_PARAGRAPH,
    WD_BREAK,
    WD_LINE_SPACING,
    WD_TAB_ALIGNMENT,
    WD_TAB_LEADER,
)
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Pt, RGBColor

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SOURCE = HERE / "manual.md"
OUTPUT = HERE / "街商汇-系统用户操作手册-v1.18.docx"

GREEN_DARK = RGBColor(0x14, 0x53, 0x2D)
GREEN = RGBColor(0x16, 0x65, 0x34)
GREEN_LIGHT = "DCFCE7"
INK = RGBColor(0x1F, 0x29, 0x37)
GRAY = RGBColor(0x6B, 0x72, 0x80)
BODY_FONT = "宋体"
HEAD_FONT = "微软雅黑"
MONO_FONT = "Consolas"
CONTENT_WIDTH_CM = 16.2


def set_run_font(run, *, name=BODY_FONT, size=None, bold=None, color=None, italic=None):
    run.font.name = name
    rpr = run._element.get_or_add_rPr()
    rfonts = rpr.find(qn("w:rFonts"))
    if rfonts is None:
        rfonts = OxmlElement("w:rFonts")
        rpr.append(rfonts)
    rfonts.set(qn("w:ascii"), name if name != BODY_FONT else "Calibri")
    rfonts.set(qn("w:hAnsi"), name if name != BODY_FONT else "Calibri")
    rfonts.set(qn("w:eastAsia"), name)
    if size is not None:
        run.font.size = Pt(size)
    if bold is not None:
        run.bold = bold
    if italic is not None:
        run.italic = italic
    if color is not None:
        run.font.color.rgb = color


def shade(element, fill):
    shd = OxmlElement("w:shd")
    shd.set(qn("w:val"), "clear")
    shd.set(qn("w:color"), "auto")
    shd.set(qn("w:fill"), fill)
    element.append(shd)


def paragraph_shading(paragraph, fill):
    shade(paragraph._p.get_or_add_pPr(), fill)


def paragraph_border(paragraph, *, edge="bottom", color="D1D5DB", size=6, space=1):
    ppr = paragraph._p.get_or_add_pPr()
    pbdr = ppr.find(qn("w:pBdr"))
    if pbdr is None:
        pbdr = OxmlElement("w:pBdr")
        ppr.append(pbdr)
    el = OxmlElement(f"w:{edge}")
    el.set(qn("w:val"), "single")
    el.set(qn("w:sz"), str(size))
    el.set(qn("w:space"), str(space))
    el.set(qn("w:color"), color)
    pbdr.append(el)


def cell_shading(cell, fill):
    shade(cell._tc.get_or_add_tcPr(), fill)


def cell_margins(cell, top=80, bottom=80, left=110, right=110):
    tcpr = cell._tc.get_or_add_tcPr()
    mar = OxmlElement("w:tcMar")
    for tag, val in (("top", top), ("left", left), ("bottom", bottom), ("right", right)):
        el = OxmlElement(f"w:{tag}")
        el.set(qn("w:w"), str(val))
        el.set(qn("w:type"), "dxa")
        mar.append(el)
    tcpr.append(mar)


def set_table_borders(table, color="D1D5DB", size=4):
    tbl = table._tbl
    tblpr = tbl.tblPr
    borders = OxmlElement("w:tblBorders")
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        el = OxmlElement(f"w:{edge}")
        el.set(qn("w:val"), "single")
        el.set(qn("w:sz"), str(size))
        el.set(qn("w:space"), "0")
        el.set(qn("w:color"), color)
        borders.append(el)
    tblpr.append(borders)


def set_table_width(table, width_cm=CONTENT_WIDTH_CM):
    tbl = table._tbl
    tblpr = tbl.tblPr
    tblw = OxmlElement("w:tblW")
    tblw.set(qn("w:w"), str(int(width_cm / 2.54 * 1440)))
    tblw.set(qn("w:type"), "dxa")
    tblpr.append(tblw)
    layout = OxmlElement("w:tblLayout")
    layout.set(qn("w:type"), "fixed")
    tblpr.append(layout)


def keep_row_together(row):
    trpr = row._tr.get_or_add_trPr()
    cant = OxmlElement("w:cantSplit")
    trpr.append(cant)


def repeat_header(row):
    trpr = row._tr.get_or_add_trPr()
    hdr = OxmlElement("w:tblHeader")
    trpr.append(hdr)


INLINE_RE = re.compile(r"(\*\*.+?\*\*|`[^`]+`)")


def add_inline(paragraph, text, *, size=10.5, color=INK, bold=False, font=BODY_FONT):
    for part in INLINE_RE.split(text):
        if not part:
            continue
        if part.startswith("**") and part.endswith("**") and len(part) > 4:
            run = paragraph.add_run(part[2:-2])
            set_run_font(run, name=font, size=size, bold=True, color=color)
        elif part.startswith("`") and part.endswith("`") and len(part) > 2:
            run = paragraph.add_run(part[1:-1])
            set_run_font(run, name=MONO_FONT, size=size - 1, bold=bold, color=RGBColor(0x37, 0x41, 0x51))
        else:
            run = paragraph.add_run(part)
            set_run_font(run, name=font, size=size, bold=bold, color=color)


def configure_styles(doc):
    styles = doc.styles

    normal = styles["Normal"]
    normal.font.name = BODY_FONT
    normal.font.size = Pt(10.5)
    normal.font.color.rgb = INK
    rpr = normal.element.get_or_add_rPr()
    rfonts = rpr.find(qn("w:rFonts"))
    if rfonts is None:
        rfonts = OxmlElement("w:rFonts")
        rpr.append(rfonts)
    rfonts.set(qn("w:ascii"), "Calibri")
    rfonts.set(qn("w:hAnsi"), "Calibri")
    rfonts.set(qn("w:eastAsia"), BODY_FONT)
    pf = normal.paragraph_format
    pf.line_spacing = 1.45
    pf.space_after = Pt(6)
    pf.space_before = Pt(0)

    specs = {
        "Heading 1": (22, GREEN_DARK, 0, 14),
        "Heading 2": (15.5, GREEN, 18, 8),
        "Heading 3": (13, INK, 14, 6),
        "Heading 4": (11.5, RGBColor(0x37, 0x41, 0x51), 10, 4),
    }
    for name, (size, color, before, after) in specs.items():
        st = styles[name]
        st.font.name = HEAD_FONT
        st.font.size = Pt(size)
        st.font.bold = True
        st.font.color.rgb = color
        rpr = st.element.get_or_add_rPr()
        rfonts = rpr.find(qn("w:rFonts"))
        if rfonts is None:
            rfonts = OxmlElement("w:rFonts")
            rpr.append(rfonts)
        rfonts.set(qn("w:ascii"), HEAD_FONT)
        rfonts.set(qn("w:hAnsi"), HEAD_FONT)
        rfonts.set(qn("w:eastAsia"), HEAD_FONT)
        pf = st.paragraph_format
        pf.space_before = Pt(before)
        pf.space_after = Pt(after)
        pf.keep_with_next = True
        pf.line_spacing = 1.2
    styles["Heading 1"].paragraph_format.page_break_before = True

    # Compact, readable TOC. Word would otherwise redefine TOC1 from the
    # heading formatting and produce a very airy (multi-page) table.
    for wanted, indent_cm, size, color, bold in (
        ("toc 1", 0.0, 10.5, INK, True),
        ("toc 2", 0.65, 10, RGBColor(0x4B, 0x55, 0x63), False),
        ("toc 3", 1.25, 9.5, RGBColor(0x4B, 0x55, 0x63), False),
    ):
        st = next((s for s in styles if s.name.lower() == wanted), None)
        if st is None:
            continue
        st.font.name = HEAD_FONT if bold else BODY_FONT
        st.font.size = Pt(size)
        st.font.bold = bold
        st.font.color.rgb = color
        rpr = st.element.get_or_add_rPr()
        rfonts = rpr.find(qn("w:rFonts"))
        if rfonts is None:
            rfonts = OxmlElement("w:rFonts")
            rpr.append(rfonts)
        rfonts.set(qn("w:ascii"), HEAD_FONT if bold else "Calibri")
        rfonts.set(qn("w:hAnsi"), HEAD_FONT if bold else "Calibri")
        rfonts.set(qn("w:eastAsia"), HEAD_FONT if bold else BODY_FONT)
        pf = st.paragraph_format
        pf.line_spacing = 1.12
        pf.space_before = Pt(0)
        pf.space_after = Pt(2)
        pf.left_indent = Cm(indent_cm)
        pf.first_line_indent = Cm(0)
        pf.tab_stops.add_tab_stop(Cm(CONTENT_WIDTH_CM), WD_TAB_ALIGNMENT.RIGHT, WD_TAB_LEADER.DOTS)
        # Auto-redefinition is what turned TOC1 into a 22pt bold style.
        for el in st.element.findall(qn("w:autoRedefine")):
            st.element.remove(el)


def enable_modern_compatibility(doc):
    """Mark the document as Word 2013+ so Word does not open it in
    Compatibility Mode."""
    settings = doc.settings.element
    compat = settings.find(qn("w:compat"))
    if compat is None:
        compat = OxmlElement("w:compat")
        settings.append(compat)
    for existing in compat.findall(qn("w:compatSetting")):
        if existing.get(qn("w:name")) == "compatibilityMode":
            existing.set(qn("w:val"), "15")
            return
    cs = OxmlElement("w:compatSetting")
    cs.set(qn("w:name"), "compatibilityMode")
    cs.set(qn("w:uri"), "http://schemas.microsoft.com/office/word")
    cs.set(qn("w:val"), "15")
    compat.append(cs)


def add_page_number_footer(section):
    footer = section.footer
    p = footer.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.space_before = Pt(4)

    run = p.add_run("第 ")
    set_run_font(run, size=9, color=GRAY)
    for instr in ("PAGE",):
        fld_begin = OxmlElement("w:fldChar")
        fld_begin.set(qn("w:fldCharType"), "begin")
        r1 = p.add_run()
        r1._r.append(fld_begin)
        it = OxmlElement("w:instrText")
        it.set(qn("xml:space"), "preserve")
        it.text = f" {instr} "
        r2 = p.add_run()
        r2._r.append(it)
        fld_sep = OxmlElement("w:fldChar")
        fld_sep.set(qn("w:fldCharType"), "separate")
        r3 = p.add_run()
        r3._r.append(fld_sep)
        r4 = p.add_run("1")
        set_run_font(r4, size=9, color=GRAY)
        fld_end = OxmlElement("w:fldChar")
        fld_end.set(qn("w:fldCharType"), "end")
        r5 = p.add_run()
        r5._r.append(fld_end)
    run = p.add_run(" 页 / 共 ")
    set_run_font(run, size=9, color=GRAY)
    for instr in ("NUMPAGES",):
        fld_begin = OxmlElement("w:fldChar")
        fld_begin.set(qn("w:fldCharType"), "begin")
        r1 = p.add_run()
        r1._r.append(fld_begin)
        it = OxmlElement("w:instrText")
        it.set(qn("xml:space"), "preserve")
        it.text = f" {instr} "
        r2 = p.add_run()
        r2._r.append(it)
        fld_sep = OxmlElement("w:fldChar")
        fld_sep.set(qn("w:fldCharType"), "separate")
        r3 = p.add_run()
        r3._r.append(fld_sep)
        r4 = p.add_run("1")
        set_run_font(r4, size=9, color=GRAY)
        fld_end = OxmlElement("w:fldChar")
        fld_end.set(qn("w:fldCharType"), "end")
        r5 = p.add_run()
        r5._r.append(fld_end)
    run = p.add_run(" 页")
    set_run_font(run, size=9, color=GRAY)


def add_header(section, meta):
    header = section.header
    p = header.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.LEFT
    paragraph_border(p, edge="bottom", color="E5E7EB", size=4, space=2)
    run = p.add_run(meta.get("title", "系统用户操作手册"))
    set_run_font(run, size=9, color=GRAY)
    run = p.add_run("    " + meta.get("version", ""))
    set_run_font(run, size=9, color=GRAY)


def add_cover(doc, meta):
    for _ in range(1):
        doc.add_paragraph()

    logo = doc.add_paragraph()
    logo.alignment = WD_ALIGN_PARAGRAPH.CENTER
    logo.paragraph_format.space_after = Pt(12)
    logo.add_run().add_picture(str(ROOT / "src/WebApp/wwwroot/favicon.png"), width=Cm(2.0))

    p = doc.add_paragraph()
    p.paragraph_format.space_after = Pt(6)
    run = p.add_run("捷尚慧 · 快捷 时尚 智慧")
    set_run_font(run, name="Calibri", size=10, color=GREEN, bold=True)

    p = doc.add_paragraph()
    p.paragraph_format.space_after = Pt(24)
    run = p.add_run("街商汇")
    set_run_font(run, name=HEAD_FONT, size=18, color=INK, bold=True)

    p = doc.add_paragraph()
    p.paragraph_format.space_after = Pt(4)
    run = p.add_run("系统用户操作手册")
    set_run_font(run, name=HEAD_FONT, size=38, color=GREEN_DARK, bold=True)

    p = doc.add_paragraph()
    p.paragraph_format.space_after = Pt(14)
    run = p.add_run(meta.get("subtitle", "概述 平台部分 商家部分 客户部分"))
    set_run_font(run, name=HEAD_FONT, size=15, color=GREEN)

    p = doc.add_paragraph()
    p.paragraph_format.space_after = Pt(10)
    paragraph_border(p, edge="bottom", color="166534", size=18, space=1)

    p = doc.add_paragraph()
    p.paragraph_format.space_before = Pt(16)
    p.paragraph_format.space_after = Pt(8)
    run = p.add_run("（含系统使用说明）")
    set_run_font(run, name=HEAD_FONT, size=16, color=INK)

    p = doc.add_paragraph()
    p.paragraph_format.space_after = Pt(60)
    run = p.add_run("从开店、上架、收银到治理与集采的完整操作指引")
    set_run_font(run, name=BODY_FONT, size=11, color=GRAY)

    info = doc.add_table(rows=5, cols=2)
    info.alignment = WD_TABLE_ALIGNMENT.LEFT
    info.autofit = False
    labels = [
        ("版本", meta.get("version", "V1.0")),
        ("发布日期", meta.get("date", "")),
        ("适用平台", "街商汇"),
        ("技术支持", "街商汇信息技术（威海）有限公司"),
        ("文档密级", "内部资料"),
    ]
    for idx, (label, value) in enumerate(labels):
        c0, c1 = info.rows[idx].cells
        c0.width = Cm(3.2)
        c1.width = Cm(9)
        p0 = c0.paragraphs[0]
        p0.paragraph_format.space_after = Pt(4)
        add_inline(p0, label, size=9.5, color=GRAY)
        p1 = c1.paragraphs[0]
        p1.paragraph_format.space_after = Pt(4)
        add_inline(p1, value, size=9.5, color=INK, bold=True)
        for cell in (c0, c1):
            cell_margins(cell, 30, 30, 0, 0)
    set_table_borders(info, color="FFFFFF", size=0)

    doc.add_page_break()


def add_toc(doc):
    p = doc.add_paragraph()
    p.paragraph_format.space_before = Pt(0)
    p.paragraph_format.space_after = Pt(18)
    run = p.add_run("目录")
    set_run_font(run, name=HEAD_FONT, size=22, color=GREEN_DARK, bold=True)
    paragraph_border(p, edge="bottom", color="D1D5DB", size=6, space=4)

    p = doc.add_paragraph()
    run = p.add_run()
    fld_begin = OxmlElement("w:fldChar")
    fld_begin.set(qn("w:fldCharType"), "begin")
    run._r.append(fld_begin)

    run = p.add_run()
    instr = OxmlElement("w:instrText")
    instr.set(qn("xml:space"), "preserve")
    instr.text = ' TOC \\o "1-3" \\h \\z \\u '
    run._r.append(instr)

    run = p.add_run()
    sep = OxmlElement("w:fldChar")
    sep.set(qn("w:fldCharType"), "separate")
    run._r.append(sep)

    run = p.add_run("目录将在打开文档时自动更新；如未更新，请右键选择“更新域”。")
    set_run_font(run, size=10, color=GRAY)

    run = p.add_run()
    end = OxmlElement("w:fldChar")
    end.set(qn("w:fldCharType"), "end")
    run._r.append(end)

    settings = doc.settings.element
    update = OxmlElement("w:updateFields")
    update.set(qn("w:val"), "true")
    settings.append(update)


def add_screenshot(doc, relative_path, caption):
    path = (HERE / relative_path).resolve()
    if not path.is_relative_to(HERE) or not path.is_file():
        raise ValueError(f"截图不存在或超出手册目录: {relative_path}")
    with Image.open(path) as image:
        width, height = image.size
    height_cm = min(17.5, 8.2 * height / width) if height > width else min(17.5, CONTENT_WIDTH_CM * height / width)
    width_cm = height_cm * width / height
    paragraph = doc.add_paragraph()
    paragraph.alignment = WD_ALIGN_PARAGRAPH.CENTER
    paragraph.paragraph_format.keep_with_next = True
    paragraph.paragraph_format.space_before = Pt(8)
    paragraph.paragraph_format.space_after = Pt(4)
    shape = paragraph.add_run().add_picture(str(path), width=Cm(width_cm), height=Cm(height_cm))
    shape._inline.docPr.set("descr", caption)
    label = doc.add_paragraph(style="Caption")
    label.alignment = WD_ALIGN_PARAGRAPH.CENTER
    label.paragraph_format.space_after = Pt(12)
    add_inline(label, caption, size=9.5, color=GRAY)


def add_body_paragraph(doc, text, *, indent=True):
    p = doc.add_paragraph()
    pf = p.paragraph_format
    if indent:
        pf.first_line_indent = Pt(21)
    add_inline(p, text, size=10.5)
    return p


def add_bullet(doc, text):
    p = doc.add_paragraph()
    pf = p.paragraph_format
    pf.left_indent = Cm(0.74)
    pf.first_line_indent = Cm(-0.74)
    pf.space_after = Pt(3)
    add_inline(p, "•  " + text, size=10.5)
    return p


def add_numbered(doc, number, text):
    p = doc.add_paragraph()
    pf = p.paragraph_format
    pf.left_indent = Cm(0.85)
    pf.first_line_indent = Cm(-0.85)
    pf.space_after = Pt(3)
    add_inline(p, f"{number}.  " + text, size=10.5)
    return p


def add_note(doc, lines):
    table = doc.add_table(rows=1, cols=1)
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    table.autofit = False
    set_table_width(table)
    cell = table.cell(0, 0)
    cell.width = Cm(CONTENT_WIDTH_CM)
    cell_shading(cell, "F0FDF4")
    cell_margins(cell, 120, 120, 160, 160)
    keep_row_together(table.rows[0])

    tbl = table._tbl
    tblpr = tbl.tblPr
    borders = OxmlElement("w:tblBorders")
    for edge, sz, color in (("top", 0, "FFFFFF"), ("left", 24, "16A34A"), ("bottom", 0, "FFFFFF"), ("right", 0, "FFFFFF")):
        el = OxmlElement(f"w:{edge}")
        el.set(qn("w:val"), "single" if sz else "nil")
        el.set(qn("w:sz"), str(sz))
        el.set(qn("w:space"), "0")
        el.set(qn("w:color"), color)
        borders.append(el)
    tblpr.append(borders)

    p = cell.paragraphs[0]
    p.paragraph_format.space_after = Pt(0)
    p.paragraph_format.line_spacing = 1.35
    first = True
    for line in lines:
        if not first:
            p.add_run().add_break()
        add_inline(p, line, size=9.5, color=RGBColor(0x16, 0x4E, 0x3B))
        first = False

    spacer = doc.add_paragraph()
    spacer.paragraph_format.space_after = Pt(0)
    spacer.paragraph_format.space_before = Pt(0)
    spacer.paragraph_format.line_spacing = 0.6


def add_code_block(doc, lines):
    table = doc.add_table(rows=1, cols=1)
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    table.autofit = False
    set_table_width(table)
    cell = table.cell(0, 0)
    cell.width = Cm(CONTENT_WIDTH_CM)
    cell_shading(cell, "F9FAFB")
    cell_margins(cell, 100, 100, 160, 160)
    keep_row_together(table.rows[0])
    set_table_borders(table, color="E5E7EB", size=4)

    p = cell.paragraphs[0]
    p.paragraph_format.space_after = Pt(0)
    p.paragraph_format.line_spacing = 1.1
    for idx, line in enumerate(lines):
        if idx:
            p.add_run().add_break()
        run = p.add_run(line)
        set_run_font(run, name=MONO_FONT, size=8.5, color=RGBColor(0x37, 0x41, 0x51))

    spacer = doc.add_paragraph()
    spacer.paragraph_format.space_after = Pt(0)
    spacer.paragraph_format.space_before = Pt(0)
    spacer.paragraph_format.line_spacing = 0.6


def add_table(doc, rows):
    if not rows:
        return
    cols = max(len(r) for r in rows)
    rows = [r + [""] * (cols - len(r)) for r in rows]
    table = doc.add_table(rows=len(rows), cols=cols)
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    table.autofit = False
    set_table_width(table)
    set_table_borders(table)

    # Column widths: weight by the longest cell, clamped.
    weights = []
    for c in range(cols):
        longest = max(len(re.sub(r"[*`]", "", row[c])) for row in rows)
        weights.append(max(5, min(34, longest)))
    total = sum(weights)
    widths = [CONTENT_WIDTH_CM * w / total for w in weights]
    widths = [max(1.5, w) for w in widths]
    scale = CONTENT_WIDTH_CM / sum(widths)
    widths = [w * scale for w in widths]

    font_size = 9 if cols <= 4 else 8.5
    for ri, row in enumerate(rows):
        tr = table.rows[ri]
        keep_row_together(tr)
        if ri == 0:
            repeat_header(tr)
        for ci, value in enumerate(row):
            cell = tr.cells[ci]
            cell.width = Cm(widths[ci])
            cell_margins(cell, 80, 80, 110, 110)
            if ri == 0:
                cell_shading(cell, "166534")
            elif ri % 2 == 0:
                cell_shading(cell, "F8FAF8")
            p = cell.paragraphs[0]
            p.paragraph_format.space_after = Pt(0)
            p.paragraph_format.space_before = Pt(0)
            p.paragraph_format.line_spacing = 1.2
            if ri == 0:
                add_inline(p, value, size=font_size, color=RGBColor(0xFF, 0xFF, 0xFF), bold=True, font=HEAD_FONT)
            else:
                add_inline(p, value, size=font_size, color=INK)

    spacer = doc.add_paragraph()
    spacer.paragraph_format.space_after = Pt(0)
    spacer.paragraph_format.space_before = Pt(0)
    spacer.paragraph_format.line_spacing = 0.6


def add_hr(doc):
    p = doc.add_paragraph()
    p.paragraph_format.space_before = Pt(6)
    p.paragraph_format.space_after = Pt(10)
    paragraph_border(p, edge="bottom", color="E5E7EB", size=4, space=1)


def parse_front_matter(text):
    meta = {}
    body = text
    if text.startswith("---"):
        end = text.find("\n---", 3)
        if end != -1:
            for line in text[3:end].splitlines():
                if ":" in line:
                    k, v = line.split(":", 1)
                    meta[k.strip()] = v.strip()
            body = text[end + 4 :]
    return meta, body.lstrip("\n")


def is_table_row(line):
    return line.strip().startswith("|") and line.strip().endswith("|")


def split_row(line):
    return [c.strip() for c in line.strip().strip("|").split("|")]


def build():
    text = SOURCE.read_text(encoding="utf-8")
    meta, body = parse_front_matter(text)

    doc = Document()
    configure_styles(doc)
    enable_modern_compatibility(doc)

    section = doc.sections[0]
    section.page_width = Cm(21)
    section.page_height = Cm(29.7)
    section.top_margin = Cm(2.2)
    section.bottom_margin = Cm(2.0)
    section.left_margin = Cm(2.4)
    section.right_margin = Cm(2.4)
    section.header_distance = Cm(1.1)
    section.footer_distance = Cm(1.1)
    section.different_first_page_header_footer = True

    add_header(section, meta)
    add_page_number_footer(section)

    props = doc.core_properties
    props.title = meta.get("title", "街商汇系统用户操作手册")
    props.subject = "系统用户操作手册与系统使用说明"
    props.author = "街商汇项目组"
    props.company = "街商汇"
    props.language = "zh-CN"

    add_cover(doc, meta)
    add_toc(doc)

    lines = body.splitlines()
    i = 0
    in_code = False
    code_lines = []
    note_lines = []
    first_h1 = True

    def flush_note():
        nonlocal note_lines
        if note_lines:
            add_note(doc, note_lines)
            note_lines = []

    while i < len(lines):
        raw = lines[i]
        line = raw.rstrip()
        stripped = line.strip()

        if in_code:
            if stripped.startswith("```"):
                in_code = False
                add_code_block(doc, code_lines)
                code_lines = []
            else:
                code_lines.append(line)
            i += 1
            continue

        if stripped.startswith("```"):
            flush_note()
            in_code = True
            code_lines = []
            i += 1
            continue

        if stripped.startswith(">"):
            content = stripped[1:].strip()
            note_lines.append(content)
            i += 1
            continue
        else:
            flush_note()

        if not stripped:
            i += 1
            continue

        screenshot = re.fullmatch(r"!\[([^\]]+)\]\(([^)]+)\)", stripped)
        if screenshot:
            add_screenshot(doc, screenshot.group(2), screenshot.group(1))
            i += 1
            continue

        if stripped.startswith("<!--"):
            i += 1
            continue

        if stripped == "---":
            add_hr(doc)
            i += 1
            continue

        if stripped.startswith("# "):
            h = doc.add_heading(level=1)
            add_inline(h, stripped[2:].strip(), size=22, color=GREEN_DARK, bold=True, font=HEAD_FONT)
            first_h1 = False
            i += 1
            continue

        if stripped.startswith("### "):
            h = doc.add_heading(level=3)
            add_inline(h, stripped[4:].strip(), size=13, color=INK, bold=True, font=HEAD_FONT)
            i += 1
            continue

        if stripped.startswith("## "):
            h = doc.add_heading(level=2)
            add_inline(h, stripped[3:].strip(), size=15.5, color=GREEN, bold=True, font=HEAD_FONT)
            i += 1
            continue

        if stripped.startswith("#### "):
            h = doc.add_heading(level=4)
            add_inline(h, stripped[5:].strip(), size=11.5, color=RGBColor(0x37, 0x41, 0x51), bold=True, font=HEAD_FONT)
            i += 1
            continue

        if is_table_row(line):
            table_lines = []
            while i < len(lines) and is_table_row(lines[i]):
                table_lines.append(lines[i].strip())
                i += 1
            rows = []
            for idx, tl in enumerate(table_lines):
                if idx == 1 and re.fullmatch(r"\|[\s\-:|]+\|", tl):
                    continue
                rows.append(split_row(tl))
            add_table(doc, rows)
            continue

        if re.match(r"^\d+\.\s+", stripped):
            flush_note()
            while i < len(lines):
                m = re.match(r"^(\d+)\.\s+(.*)$", lines[i].strip())
                if not m:
                    break
                add_numbered(doc, m.group(1), m.group(2))
                i += 1
            continue

        if stripped.startswith("- "):
            flush_note()
            while i < len(lines):
                s = lines[i].strip()
                if not s.startswith("- "):
                    break
                add_bullet(doc, s[2:].strip())
                i += 1
            continue

        add_body_paragraph(doc, stripped)
        i += 1

    flush_note()
    if in_code and code_lines:
        add_code_block(doc, code_lines)

    doc.save(str(OUTPUT))
    print(f"saved: {OUTPUT}")
    print(f"paragraphs={len(doc.paragraphs)} tables={len(doc.tables)}")


if __name__ == "__main__":
    build()
