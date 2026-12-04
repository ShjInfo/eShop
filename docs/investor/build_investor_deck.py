#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Build the 街商汇 investor deck (16:9, editable)."""
from __future__ import annotations

from pathlib import Path

from pptx import Presentation
from pptx.chart.data import CategoryChartData
from pptx.dml.color import RGBColor
from pptx.enum.chart import XL_CHART_TYPE, XL_LEGEND_POSITION
from pptx.enum.dml import MSO_LINE_DASH_STYLE
from pptx.enum.shapes import MSO_CONNECTOR, MSO_SHAPE
from pptx.enum.text import MSO_ANCHOR, PP_ALIGN
from pptx.oxml.ns import qn
from pptx.util import Inches, Pt
from pptx.oxml import parse_xml
from lxml import etree

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "docs" / "investor"
OUT.mkdir(parents=True, exist_ok=True)
DECK = OUT / "街商汇-投资人路演-v1.0.pptx"

MARK = ROOT / "src/WebApp/wwwroot/favicon.png"
LOGO_DARK = ROOT / "src/WebApp/wwwroot/images/logo-header.png"
LOGO_LIGHT = ROOT / "src/WebApp/wwwroot/images/logo-footer.png"

FONT = "微软雅黑"
GREEN = RGBColor(0x14, 0x53, 0x2D)
GREEN_DARK = RGBColor(0x0F, 0x3D, 0x22)
GREEN_TINT = RGBColor(0xE8, 0xF3, 0xEC)
TERRA = RGBColor(0xC8, 0x40, 0x32)
CREAM = RGBColor(0xFF, 0xF8, 0xED)
WHITE = RGBColor(0xFF, 0xFF, 0xFF)
INK = RGBColor(0x1F, 0x29, 0x37)
GRAY = RGBColor(0x6B, 0x72, 0x80)
LIGHT_GRAY = RGBColor(0xE5, 0xE7, 0xEB)
MID_GRAY = RGBColor(0x9C, 0xA3, 0xAF)
SOFT_GREEN = RGBColor(0x8F, 0xB5, 0x9E)

SW, SH = 13.333, 7.5
ML = 0.65
CW = 12.03


def set_font(run, size=14, color=INK, bold=False, name=FONT, italic=False):
    run.font.name = name
    run.font.size = Pt(size)
    run.font.bold = bold
    run.font.italic = italic
    run.font.color.rgb = color
    rpr = run._r.get_or_add_rPr()
    ea = rpr.find(qn("a:ea"))
    if ea is None:
        ea = etree.SubElement(rpr, qn("a:ea"))
    ea.set("typeface", name)


def add_slide(prs, bg=CREAM):
    slide = prs.slides.add_slide(prs.slide_layouts[6])
    fill = slide.background.fill
    fill.solid()
    fill.fore_color.rgb = bg
    return slide


def add_text(slide, x, y, w, h, text, size=14, color=INK, bold=False,
             align=PP_ALIGN.LEFT, anchor=MSO_ANCHOR.TOP, line=1.15,
             name=FONT, italic=False):
    tb = slide.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
    tf = tb.text_frame
    tf.word_wrap = True
    tf.margin_left = 0
    tf.margin_right = 0
    tf.margin_top = 0
    tf.margin_bottom = 0
    tf.vertical_anchor = anchor
    p = tf.paragraphs[0]
    p.alignment = align
    p.line_spacing = line
    run = p.add_run()
    run.text = text
    set_font(run, size, color, bold, name, italic)
    return tb


def add_paragraphs(slide, x, y, w, h, items, anchor=MSO_ANCHOR.TOP, line=1.18):
    """items: list of dict(text,size,color,bold,space_before,align)"""
    tb = slide.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
    tf = tb.text_frame
    tf.word_wrap = True
    tf.margin_left = 0
    tf.margin_right = 0
    tf.margin_top = 0
    tf.margin_bottom = 0
    tf.vertical_anchor = anchor
    first = True
    for item in items:
        p = tf.paragraphs[0] if first else tf.add_paragraph()
        first = False
        p.alignment = item.get("align", PP_ALIGN.LEFT)
        p.line_spacing = item.get("line", line)
        if item.get("space_before") is not None:
            p.space_before = Pt(item["space_before"])
        if item.get("space_after") is not None:
            p.space_after = Pt(item["space_after"])
        run = p.add_run()
        run.text = item["text"]
        set_font(run, item.get("size", 14), item.get("color", INK), item.get("bold", False))
    return tb


def add_bullets(slide, x, y, w, h, bullets, size=13, color=INK, gap=8, bullet_color=None):
    items = []
    for b in bullets:
        items.append({"text": "·  " + b, "size": size, "color": color,
                      "space_after": gap, "line": 1.2})
    return add_paragraphs(slide, x, y, w, h, items)


def add_card(slide, x, y, w, h, fill=WHITE, line=LIGHT_GRAY, radius=0.08, line_width=0.8):
    sh = slide.shapes.add_shape(MSO_SHAPE.ROUNDED_RECTANGLE, Inches(x), Inches(y), Inches(w), Inches(h))
    sh.fill.solid()
    sh.fill.fore_color.rgb = fill
    sh.line.color.rgb = line
    sh.line.width = Pt(line_width)
    sh.shadow.inherit = False
    try:
        sh.adjustments[0] = radius
    except Exception:
        pass
    return sh


def add_rect(slide, x, y, w, h, fill, line=None, line_width=0.8):
    sh = slide.shapes.add_shape(MSO_SHAPE.RECTANGLE, Inches(x), Inches(y), Inches(w), Inches(h))
    sh.fill.solid()
    sh.fill.fore_color.rgb = fill
    if line is None:
        sh.line.fill.background()
    else:
        sh.line.color.rgb = line
        sh.line.width = Pt(line_width)
    sh.shadow.inherit = False
    return sh


def add_pill(slide, x, y, w, h, text, fill=GREEN_TINT, color=GREEN, size=11, line=None):
    sh = slide.shapes.add_shape(MSO_SHAPE.ROUNDED_RECTANGLE, Inches(x), Inches(y), Inches(w), Inches(h))
    sh.fill.solid()
    sh.fill.fore_color.rgb = fill
    if line is None:
        sh.line.fill.background()
    else:
        sh.line.color.rgb = line
        sh.line.width = Pt(0.8)
    sh.shadow.inherit = False
    try:
        sh.adjustments[0] = 0.5
    except Exception:
        pass
    tf = sh.text_frame
    tf.margin_left = 0
    tf.margin_right = 0
    tf.margin_top = 0
    tf.margin_bottom = 0
    tf.vertical_anchor = MSO_ANCHOR.MIDDLE
    p = tf.paragraphs[0]
    p.alignment = PP_ALIGN.CENTER
    run = p.add_run()
    run.text = text
    set_font(run, size, color, True)
    return sh


def add_circle(slide, x, y, d, fill=None, line=None, width=1.0, dash=None):
    sh = slide.shapes.add_shape(MSO_SHAPE.OVAL, Inches(x), Inches(y), Inches(d), Inches(d))
    if fill is None:
        sh.fill.background()
    else:
        sh.fill.solid()
        sh.fill.fore_color.rgb = fill
    if line is None:
        sh.line.fill.background()
    else:
        sh.line.color.rgb = line
        sh.line.width = Pt(width)
        if dash:
            sh.line.dash_style = dash
    sh.shadow.inherit = False
    return sh


def add_line(slide, x1, y1, x2, y2, color=LIGHT_GRAY, width=1.0, dash=None):
    line = slide.shapes.add_connector(MSO_CONNECTOR.STRAIGHT, Inches(x1), Inches(y1), Inches(x2), Inches(y2))
    line.line.color.rgb = color
    line.line.width = Pt(width)
    if dash:
        line.line.dash_style = dash
    return line


def add_logo(slide, path, x, y, width):
    return slide.shapes.add_picture(str(path), Inches(x), Inches(y), width=Inches(width))


def add_header(slide, section, title, subtitle=None):
    add_text(slide, ML, 0.34, 7.0, 0.25, section, 9.5, TERRA, True)
    add_text(slide, ML, 0.62, CW, 0.55, title, 28, GREEN, True)
    if subtitle:
        add_text(slide, ML, 1.18, CW, 0.34, subtitle, 12.5, GRAY)


def add_footer(slide, page, dark=False):
    c = RGBColor(0xD1, 0xD5, 0xDB) if dark else MID_GRAY
    label = f"{page:02d}" if isinstance(page, int) else str(page)
    add_line(slide, ML, 7.08, SW - ML, 7.08, c, 0.6)
    add_text(slide, ML, 7.15, 7.0, 0.2, "街商汇 · 投资人沟通稿 · 2026.11", 8, c)
    add_text(slide, SW - ML - 0.7, 7.13, 0.7, 0.2, label, 9, c, True, PP_ALIGN.RIGHT)


def add_source(slide, text, y=6.55, width=CW):
    add_text(slide, ML, y, width, 0.35, text, 8.5, GRAY, False, PP_ALIGN.LEFT, line=1.1)


def add_notes(slide, text):
    slide.notes_slide.notes_text_frame.text = text


def metric_card(slide, x, y, w, h, label, value, note="", accent=GREEN):
    add_card(slide, x, y, w, h, WHITE)
    add_text(slide, x + 0.22, y + 0.18, w - 0.44, 0.25, label, 10, GRAY, True)
    add_text(slide, x + 0.22, y + 0.45, w - 0.44, 0.5, value, 26, accent, True)
    if note:
        add_text(slide, x + 0.22, y + h - 0.42, w - 0.44, 0.3, note, 9.5, GRAY)


def add_appendix_58(prs):
    """附录：58 同城模式实证与街商汇验证线（备用页，不计入路演时长）。"""
    # ------------------------------------------------------------ A1 58 退潮
    s = add_slide(prs)
    add_header(s, "附 01 / 竞争实证", "58 同城：信息黄页的退潮")
    add_text(s, 0.65, 1.22, 12.0, 0.3,
             "二十年把“信息差”做成生意，也在信息不再稀缺时失去定价权。", 12.5, GRAY)

    add_text(s, 0.65, 1.6, 4.7, 0.28, "营收（亿元，媒体口径）", 10, GRAY, True)
    for year, value, label, color in (("2019", 155.8, "155.8", GREEN),
                                       ("2024", 65.0, "65", TERRA)):
        y = 1.95 if year == "2019" else 2.45
        w = 3.55 * value / 155.8
        add_text(s, 0.65, y + 0.02, 0.75, 0.25, year, 10, GRAY, True)
        add_rect(s, 1.45, y, w, 0.28, color)
        add_text(s, 1.5 + w, y + 0.02, 0.9, 0.25, label, 10.5, color, True)

    stats = [("−15%", "2025 年一季度营收同比"),
             ("1.6 万 → 6 千", "销售团队规模（2026 年报道）"),
             ("32.3 万", "2019 年付费商户峰值")]
    for i, (big, note) in enumerate(stats):
        y = 3.0 + i * 0.58
        add_text(s, 0.65, y, 2.3, 0.35, big, 16, TERRA, True)
        add_text(s, 3.0, y + 0.06, 3.1, 0.28, note, 9.5, GRAY)
    add_text(s, 0.65, 4.9, 4.7, 0.55,
             "58 于 2020 年私有化退市，此后没有审计财报；以上为公开报道口径。",
             8.5, GRAY, False, line=1.25)

    ills = [
        ("01", "收入与效果脱钩",
         "端口费是刚性成本：房产全网通 3000–5000 元/季；2024 年 8 月取消单网后，青岛 41 家中介公开抵制涨价。"),
        ("02", "只做信息，不做交易",
         "招聘、房产、二手、本地生活被垂直平台与内容平台切走；抖音本地生活 2025 年支付 GMV 已超 8500 亿元。"),
        ("03", "信任赤字",
         "虚假招聘与房源反复出现；平台回应“只能审核入驻资质，无法监管私域沟通”。"),
    ]
    for i, (num, title, body) in enumerate(ills):
        y = 1.6 + i * 1.42
        add_card(s, 5.6, y, 7.08, 1.3, WHITE)
        add_text(s, 5.85, y + 0.14, 0.5, 0.25, num, 9.5, TERRA, True)
        add_text(s, 6.35, y + 0.11, 6.1, 0.3, title, 14.5, GREEN, True)
        add_text(s, 5.85, y + 0.52, 6.55, 0.7, body, 10, INK, False, line=1.28)

    add_rect(s, 0.65, 5.98, 12.03, 0.62, GREEN_TINT)
    add_text(s, 0.9, 6.12, 11.5, 0.3,
             "58 的教训不是流量不够，而是只卖曝光、不碰交易，最终把定价权交给了别人。",
             13.5, GREEN, True)
    add_source(s, "来源：网经社、新浪财经、证券时报、重庆日报等公开报道（2024–2026）及公开端口报价整理；均为媒体口径，未经审计。", 6.72)
    add_footer(s, "A1")
    add_notes(s, "备用页。若投资人问“58 不就是服务本地商家的吗”，用这一页回答：58 卖的是曝光，不是交易；"
                 "它的衰退不是流量问题，是收入结构问题。数据均为公开报道口径，不当作审计结论。")

    # ------------------------------------------------------------ A2 对照与验证
    s = add_slide(prs)
    add_header(s, "附 02 / 竞争实证", "对照与验证：不做“街区版 58”")
    add_text(s, 0.65, 1.22, 12.0, 0.3,
             "和 58 拉开差距的不是功能清单，而是交易、归属与治理。", 12.5, GRAY)

    rows = [
        ["维度", "58 同城", "街商汇"],
        ["收入", "端口费 + 竞价广告", "工具 + 1% 成交 + 集采"],
        ["交易", "无，线下成交", "下单 / POS / 库存 / 财务"],
        ["客户", "归平台", "台账归店，可带走"],
        ["治理", "平台单方定价", "街商会 + 费率封顶"],
        ["扩张", "全国扫城", "单街密度复制"],
        ["老化风险", "信息差消失、被切割", "密度不够、治理空转"],
    ]
    table_shape = s.shapes.add_table(len(rows), 3, Inches(0.65), Inches(1.55), Inches(7.2), Inches(3.64))
    table = table_shape.table
    for i, w in enumerate((1.3, 2.85, 3.05)):
        table.columns[i].width = Inches(w)
    for r, row in enumerate(rows):
        table.rows[r].height = Inches(0.52)
        for c, value in enumerate(row):
            cell = table.cell(r, c)
            cell.margin_left = Inches(0.12)
            cell.margin_right = Inches(0.08)
            cell.margin_top = Inches(0.04)
            cell.margin_bottom = Inches(0.04)
            cell.vertical_anchor = MSO_ANCHOR.MIDDLE
            p = cell.text_frame.paragraphs[0]
            p.alignment = PP_ALIGN.LEFT if c == 0 else PP_ALIGN.CENTER
            run = p.add_run()
            run.text = value
            if r == 0:
                set_font(run, 9.8, WHITE, True)
                cell.fill.solid()
                cell.fill.fore_color.rgb = GREEN if c == 2 else GREEN_DARK
            else:
                set_font(run, 9.3, INK, c == 2)
                cell.fill.solid()
                cell.fill.fore_color.rgb = GREEN_TINT if c == 2 else (WHITE if r % 2 else RGBColor(0xFA, 0xFA, 0xF8))

    add_text(s, 8.15, 1.55, 4.5, 0.3, "我们的五条验证线", 12, GREEN, True)
    checks = ["90 天内 20 家付费店", "月流失 ≤ 3%", "平台订单占店 GMV ≥ 30%",
              "商家净成本 ≤ GMV 0.6%", "12 个月续费率 ≥ 70%"]
    for i, item in enumerate(checks):
        y = 1.95 + i * 0.52
        add_text(s, 8.15, y, 0.45, 0.25, f"0{i+1}", 9, TERRA, True)
        add_text(s, 8.65, y - 0.02, 4.0, 0.28, item, 10.8, INK, True)
    add_text(s, 8.15, 4.62, 4.45, 0.7,
             "五条同时成立才按街复制；否则退回工具定位，不扩街。",
             9.5, GRAY, False, line=1.3)

    add_rect(s, 0.65, 5.35, 12.03, 0.66, GREEN)
    add_text(s, 0.9, 5.5, 11.5, 0.35,
             "58 证明了信息黄页的黄昏；机会在它没做的那一半——交易、账本、治理。",
             13.5, WHITE, True)
    add_source(s, "注：五条验证线为项目测算口径，尚无真实试点数据；58 数据同附 01，均为公开报道口径。", 6.25)
    add_footer(s, "A2")
    add_notes(s, "备用页，用于回答“你们和 58 有什么不同”和“怎么判断跑通了”。"
                 "左边是模式差异，右边是验证门槛；不要把五条说成已实现。")


def build():
    prs = Presentation()
    prs.slide_width = Inches(SW)
    prs.slide_height = Inches(SH)

    # ---------------------------------------------------------------- 01 cover
    s = add_slide(prs, CREAM)
    add_circle(s, 8.45, 0.75, 4.35, fill=GREEN_TINT)
    add_logo(s, MARK, 9.0, 1.25, 3.25)
    add_logo(s, LOGO_DARK, 0.65, 0.55, 2.05)
    add_text(s, 0.68, 1.75, 6.6, 0.25, "INVESTOR DECK  ·  2026.11", 10, TERRA, True)
    add_text(s, 0.65, 2.0, 6.8, 0.95, "街商汇", 60, GREEN, True)
    add_text(s, 0.68, 3.1, 7.0, 0.55, "本地商业的数字街道", 26, INK, True)
    add_line(s, 0.68, 3.86, 5.9, 3.86, GREEN, 2.0)
    add_text(s, 0.68, 4.05, 5.7, 0.9,
             "以地理信息组织商业，以线下商店为服务对象，\n由商家共享共建的本地商城系统。",
             14.5, INK, False, line=1.45)
    for i, label in enumerate(("地理优先", "店铺为本", "共享共建")):
        add_pill(s, 0.68 + i * 1.55, 5.15, 1.4, 0.38, label, GREEN_TINT, GREEN, 10.5)
    add_text(s, 0.68, 6.45, 7.0, 0.3, "街商汇信息技术（威海）有限公司  ·  技术支持", 9.5, GRAY)
    add_text(s, 9.35, 6.45, 3.3, 0.3, "内部讨论稿 · 不构成投资承诺", 8.5, GRAY, False, PP_ALIGN.RIGHT)
    add_notes(s, "开场只讲一句话：街商汇不是又一个电商平台，而是本地商业的数字街道。先让投资人记住‘地理优先、店铺为本、共享共建’三个词。")

    # ---------------------------------------------------------------- 02 one pager
    s = add_slide(prs)
    add_header(s, "00 / 一页看懂", "一页看懂街商汇")
    cards = [
        ("问题", TERRA, ["店进不了大平台：押金、年费、资质、运营门槛",
                          "进去了也没有窗口：不投流就沉底",
                          "客户、数据、结算都归平台，店只是接单的"]),
        ("我们做什么", GREEN, ["把经纬度、街道、社区作为第一主键",
                                "给每家店独立主页、客户台账、结算账户",
                                "用街商会与公开账本，把信任做成制度"]),
        ("怎么赚钱", RGBColor(0xB4, 0x53, 0x09), ["基础工具费：199 元 / 月 / 店",
                                                    "交易服务费：GMV 的 1%",
                                                    "集采服务：帮店省钱，平台留净毛利"]),
    ]
    for i, (title, color, bullets) in enumerate(cards):
        x = 0.65 + i * 4.14
        add_card(s, x, 1.55, 3.8, 3.55, WHITE)
        add_text(s, x + 0.28, 1.75, 3.2, 0.3, title, 17, color, True)
        add_line(s, x + 0.28, 2.15, x + 3.5, 2.15, LIGHT_GRAY, 0.8)
        add_bullets(s, x + 0.28, 2.35, 3.25, 2.8, bullets, 11.5, INK, 10)
    add_rect(s, 0.65, 5.6, 12.0, 0.62, GREEN)
    add_text(s, 0.9, 5.75, 11.5, 0.3, "一个街道跑通 → 复制下一条街：不靠全国货架，靠街道密度。", 14, WHITE, True)
    add_footer(s, 2)
    add_notes(s, "这一页是整份 deck 的索引：问题、方案、收入。后面的每一页都只展开其中一块。")

    # ---------------------------------------------------------------- 03 problem
    s = add_slide(prs)
    add_header(s, "01 / 问题", "街边小店，被三座山挡住")
    probs = [
        ("01", "进不去", "押金、年费、资质、拍摄、投流、客服——大平台的门槛把小微店挡在门外。"),
        ("02", "没窗口", "全国货架按品类和搜索排序，不投流就没有曝光；邻居根本看不到这家店。"),
        ("03", "留不住", "客户名单、交易数据、结算账户都在平台；店做大了，客户还是平台的。"),
    ]
    for i, (num, title, body) in enumerate(probs):
        x = 0.65 + i * 4.14
        add_card(s, x, 1.6, 3.8, 3.5, WHITE)
        add_text(s, x + 0.28, 1.8, 1.0, 0.6, num, 30, TERRA, True)
        add_text(s, x + 0.28, 2.55, 3.2, 0.4, title, 20, GREEN, True)
        add_text(s, x + 0.28, 3.05, 3.2, 1.9, body, 12, INK, False, line=1.45)
    add_rect(s, 0.65, 5.55, 12.0, 0.82, GREEN_TINT)
    add_text(s, 0.95, 5.75, 11.4, 0.42,
             "不是店不努力，是组织方式不属于三公里内的生意。", 16, GREEN, True)
    add_footer(s, 3)
    add_notes(s, "三座山是结构问题，不是能力问题。不要抱怨商家不努力，要换组织方式。")

    # ---------------------------------------------------------------- 04 opportunity
    s = add_slide(prs)
    add_header(s, "02 / 机会", "机会不在全国货架，在 1 公里生活圈")
    add_paragraphs(s, 0.65, 1.55, 5.6, 4.3, [
        {"text": "地理是主键", "size": 13, "color": TERRA, "bold": True, "space_after": 2},
        {"text": "经纬度、街道、社区先于品类与搜索；默认视图是“我周围”，不是“全网热销”。",
         "size": 12.5, "color": INK, "space_after": 14, "line": 1.4},
        {"text": "半径有边界", "size": 13, "color": TERRA, "bold": True, "space_after": 2},
        {"text": "1 公里熟悉，3 公里可履约，5 公里是上限；本地生意不需要全国曝光。",
         "size": 12.5, "color": INK, "space_after": 14, "line": 1.4},
        {"text": "一个街道一个运营单元", "size": 13, "color": TERRA, "bold": True, "space_after": 2},
        {"text": "先做 20 家跑通，再加密到 100 家；每多一条街，复用同一套产品与治理。",
         "size": 12.5, "color": INK, "space_after": 0, "line": 1.4},
    ])
    cx, cy = 9.35, 3.85
    for d, label in ((2.0, "1 km"), (3.5, "3 km"), (5.0, "5 km")):
        add_circle(s, cx - d / 2, cy - d / 2, d, None, SOFT_GREEN, 1.0, MSO_LINE_DASH_STYLE.DASH)
    for label, y in (("5 km", cy - 2.55), ("3 km", cy - 1.8), ("1 km", cy - 1.05)):
        add_rect(s, cx - 0.38, y - 0.03, 0.76, 0.27, CREAM)
        add_text(s, cx - 0.5, y + 0.01, 1.0, 0.25, label, 8.5, GRAY, False, PP_ALIGN.CENTER)
    for px, py in ((8.0, 2.6), (10.6, 2.65), (7.55, 4.9), (11.0, 4.7), (9.4, 5.25)):
        add_circle(s, px, py, 0.28, GREEN)
        add_text(s, px - 0.02, py + 0.04, 0.3, 0.18, "店", 7, WHITE, True, PP_ALIGN.CENTER)
    add_circle(s, cx - 0.1, cy - 0.1, 0.2, TERRA)
    add_text(s, cx + 0.15, cy - 0.1, 1.2, 0.25, "街心", 8.5, TERRA, True)
    add_text(s, cx - 2.0, 6.42, 4.0, 0.3, "示意：一个 1 公里街区 ≈ 100 家店", 9.5, GRAY, False, PP_ALIGN.CENTER)
    add_footer(s, 4)
    add_notes(s, "不要用全国 TAM 讲故事，用‘一条街’讲清楚怎么复制。投资人关心的是单街模型能不能成立。")

    # ---------------------------------------------------------------- 05 solution
    s = add_slide(prs)
    add_header(s, "03 / 方案", "把店当客户，而不是供给")
    sols = [
        ("地理第一", "以经纬度、街道、社区组织商业信息；曝光按距离和口碑，不按广告出价。"),
        ("店铺第一", "平台的客户是店：独立主页、客户台账、结算账户；店做大，客户还是店的。"),
        ("共建第一", "街商会审议预算与费率，公开账本按月发布；费率封顶，数据可带走。"),
    ]
    for i, (title, body) in enumerate(sols):
        x = 0.65 + i * 4.14
        add_card(s, x, 1.55, 3.8, 3.05, WHITE)
        add_text(s, x + 0.3, 1.8, 3.1, 0.3, f"0{i+1}", 11, TERRA, True)
        add_text(s, x + 0.3, 2.15, 3.1, 0.4, title, 20, GREEN, True)
        add_text(s, x + 0.3, 2.7, 3.1, 1.8, body, 12, INK, False, line=1.45)
    add_text(s, 0.65, 4.95, 3.2, 0.3, "四条不做", 11, TERRA, True)
    for i, label in enumerate(("不做全国货架", "不卖排名", "不自营", "不做资金池")):
        add_pill(s, 0.65 + i * 3.05, 5.3, 2.75, 0.42, label, WHITE, TERRA, 10.5, TERRA)
    add_text(s, 0.65, 5.98, 12.0, 0.35,
             "平台不跟店争利，收入来自店需要的服务，不来自“卡店的流量”。", 11.5, GRAY)
    add_footer(s, 5)
    add_notes(s, "这一页回答‘凭什么不是另一个美团/淘宝’。关键是产权与治理，不是功能清单。")

    # ---------------------------------------------------------------- 06 product
    s = add_slide(prs)
    add_header(s, "04 / 产品", "一条主链路，三端贯通")
    lanes = [
        ("顾客", ["附近", "店铺主页", "加购", "下单", "订单 / 售后"], GREEN),
        ("商家", ["入驻", "商品 / 库存", "POS / 订单", "进销存 / 财务", "月结"], TERRA),
        ("平台", ["审核", "配额", "街商会", "公开账本", "集采"], RGBColor(0xB4, 0x53, 0x09)),
    ]
    for row, (label, steps, color) in enumerate(lanes):
        y = 1.7 + row * 1.52
        add_rect(s, 0.65, y, 1.15, 0.82, color)
        add_text(s, 0.65, y + 0.22, 1.15, 0.3, label, 12, WHITE, True, PP_ALIGN.CENTER)
        for i, step in enumerate(steps):
            x = 2.0 + i * 2.13
            add_card(s, x, y, 1.85, 0.82, WHITE)
            add_text(s, x + 0.12, y + 0.25, 1.6, 0.3, step, 10.5, INK, True, PP_ALIGN.CENTER)
            if i < len(steps) - 1:
                add_text(s, x + 1.86, y + 0.22, 0.28, 0.3, "→", 13, MID_GRAY, True, PP_ALIGN.CENTER)
    add_text(s, 0.65, 6.3, 12.0, 0.3,
             "同一套账号、同一套店铺数据：不是三个孤立系统，而是一条业务链。", 11.5, GRAY)
    add_footer(s, 6)
    add_notes(s, "产品不是单点工具：顾客、商家、平台三端共享同一套店铺与订单数据，这是后面做治理与集采的基础。")

    # ---------------------------------------------------------------- 07 business model
    s = add_slide(prs)
    add_header(s, "05 / 商业模式", "三层收入，合计不超过流水 3%")
    rows = [
        ("01", "基础工具", "199 元 / 月 / 店", "主页、目录、订单、对账、结算", GREEN),
        ("02", "交易服务", "GMV 的 1%", "支付、结算、客服、争议处理", RGBColor(0x2F, 0x7A, 0x4F)),
        ("03", "集采服务", "采购净毛利", "帮店省 670 元/月，平台留 258 元", TERRA),
    ]
    for i, (num, title, price, desc, color) in enumerate(rows):
        y = 1.6 + i * 1.45
        add_card(s, 0.65, y, 6.55, 1.22, WHITE)
        add_text(s, 0.88, y + 0.18, 0.5, 0.3, num, 10, color, True)
        add_text(s, 1.4, y + 0.14, 1.5, 0.35, title, 15, GREEN, True)
        add_text(s, 3.0, y + 0.14, 2.0, 0.35, price, 15, color, True, PP_ALIGN.RIGHT)
        add_text(s, 1.4, y + 0.62, 5.4, 0.35, desc, 10.5, GRAY)
    add_circle(s, 9.55, 1.55, 2.2, GREEN)
    add_text(s, 8.9, 2.15, 3.3, 0.8, "3%", 54, WHITE, True, PP_ALIGN.CENTER)
    add_text(s, 8.9, 3.0, 3.3, 0.3, "费率封顶", 12, GREEN, True, PP_ALIGN.CENTER)
    add_text(s, 7.55, 4.25, 5.0, 0.45,
             "不参与定价  ·  不卖排名  ·  不自营", 13, INK, True, PP_ALIGN.CENTER)
    add_text(s, 7.55, 4.85, 5.0, 0.3, "平台只按成交额与服务收费", 10, GRAY, False, PP_ALIGN.CENTER)
    add_footer(s, 7)
    add_notes(s, "三层收入都来自‘店需要的服务’，不是广告。3% 是硬上限，先让商家算得过账，平台才活得久。")

    # ---------------------------------------------------------------- 08 unit economics
    s = add_slide(prs)
    add_header(s, "06 / 单位经济", "一家店一个月：商家净成本 529 元")
    metric_card(s, 0.65, 1.55, 2.75, 1.35, "单店月 GMV（假设）", "10 万元", "用于测算，非承诺")
    metric_card(s, 3.55, 1.55, 2.75, 1.35, "商家月费", "1,199 元", "工具 199 + 交易 1,000")
    metric_card(s, 0.65, 3.1, 2.75, 1.35, "集采月省", "670 元", "按采购净毛利口径")
    metric_card(s, 3.55, 3.1, 2.75, 1.35, "商家净成本", "529 元", "占 GMV 0.53%", TERRA)

    # stacked platform revenue bar
    total = 1457
    x0, y0, wbar, hbar = 7.15, 2.2, 5.45, 0.72
    segments = [(199, "工具费", RGBColor(0x8F, 0xB5, 0x9E)),
                (1000, "交易服务", GREEN),
                (258, "集采净毛利", TERRA)]
    x = x0
    for value, label, color in segments:
        wseg = wbar * value / total
        add_rect(s, x, y0, wseg, hbar, color)
        x += wseg
    add_text(s, x0, 1.75, wbar, 0.3, "平台月收入 1,457 元 / 店", 12, GREEN, True)
    add_text(s, x0, 3.0, wbar, 0.28,
             "199 工具   +   1,000 交易   +   258 集采净毛利", 9.5, GRAY)
    add_text(s, x0, 3.45, wbar, 0.3, "平台 take rate 1.46%", 13, TERRA, True)

    # take rate bar
    add_text(s, x0, 4.05, 1.4, 0.25, "1.46%", 9.5, GRAY, True)
    add_text(s, x0 + wbar - 0.6, 4.05, 0.6, 0.25, "3% 上限", 9.5, GRAY, True, PP_ALIGN.RIGHT)
    add_rect(s, x0, 4.35, wbar, 0.18, LIGHT_GRAY)
    add_rect(s, x0, 4.35, wbar * 1.46 / 3, 0.18, TERRA)
    add_line(s, x0 + wbar, 4.25, x0 + wbar, 4.62, GREEN, 1.2)

    add_text(s, 7.15, 4.95, 5.45, 1.2,
             "商家净成本 = 199 + 1,000 − 670 = 529 元\n平台收入 = 199 + 1,000 + 258 = 1,457 元",
             10, GRAY, False, line=1.5)
    add_source(s, "模型假设：单店月 GMV 10 万元；工具费 199 元/月；交易服务费 1%；集采月省 670 元、平台净毛利 258 元。仅为测算，待试点校准。", 6.55)
    add_footer(s, 8)
    add_notes(s, "这一页是整份 deck 的核心算术。商家净成本 0.53%，平台 take rate 1.46%，都在 3% 红线内。")

    # ---------------------------------------------------------------- 09 street economics
    s = add_slide(prs)
    add_header(s, "07 / 单街模型", "一条街，先做到 100 家店")
    for i, (stores, annual) in enumerate((("20 家", "35 万"), ("50 家", "87 万"), ("100 家", "175 万"))):
        y = 1.55 + i * 1.4
        add_text(s, 0.65, y, 1.5, 0.35, stores, 16, GREEN, True)
        add_text(s, 2.0, y - 0.05, 2.4, 0.45, annual, 24, TERRA, True)
        add_text(s, 2.0, y + 0.42, 2.4, 0.25, "年收入上限（万元）", 8.5, GRAY)
        add_line(s, 0.65, y + 0.92, 4.55, y + 0.92, LIGHT_GRAY, 0.7)

    data = CategoryChartData()
    data.categories = ["20 家", "50 家", "100 家"]
    data.add_series("年收入上限（万元）", (35, 87, 175))
    chart = s.shapes.add_chart(XL_CHART_TYPE.COLUMN_CLUSTERED, Inches(5.1), Inches(1.45),
                               Inches(7.55), Inches(4.45), data).chart
    chart.has_legend = False
    chart.has_title = True
    chart.chart_title.text_frame.text = "单街年收入上限（万元）"
    chart.chart_title.text_frame.paragraphs[0].font.size = Pt(11)
    chart.chart_title.text_frame.paragraphs[0].font.color.rgb = GREEN
    plot = chart.plots[0]
    plot.gap_width = 70
    plot.has_data_labels = True
    dl = plot.data_labels
    dl.font.size = Pt(11)
    dl.font.bold = True
    dl.font.color.rgb = GREEN
    dl.number_format = "0"
    dl.number_format_is_linked = False
    series = plot.series[0]
    series.format.fill.solid()
    series.format.fill.fore_color.rgb = GREEN
    chart.value_axis.has_major_gridlines = False
    chart.value_axis.visible = False
    chart.category_axis.tick_labels.font.size = Pt(10)
    chart.category_axis.tick_labels.font.color.rgb = GRAY

    add_rect(s, 0.65, 5.9, 12.0, 0.62, GREEN_TINT)
    add_text(s, 0.9, 6.06, 11.5, 0.3,
             "100 店 × 1,457 元/月 × 12 = 174.8 万元/年；复制 10 条街 ≈ 1,750 万元/年收入上限。",
             10.5, GREEN, True)
    add_source(s, "收入口径，不含支付通道、街区运营、合规与人力成本；也未计商户流失。用于说明单街密度，不构成业绩预测。", 6.7)
    add_footer(s, 9)
    add_notes(s, "先讲密度，再讲复制。单街 100 店是目标，20 店是起点；收入上限不等于利润。")

    # ---------------------------------------------------------------- 10 competition
    s = add_slide(prs)
    add_header(s, "08 / 竞争", "四种对手，留出一个空位")
    rows = [
        ["维度", "全国货架", "流量平台", "传统 SaaS", "街商汇"],
        ["组织方式", "品类 + 搜索", "投流 + 排名", "卖工具", "地理 + 街道"],
        ["店的位置", "供应商", "租户", "客户", "主人之一"],
        ["怎么收费", "广告 / 佣金", "广告 / 佣金", "年费", "工具 + 交易 + 集采"],
        ["数据归属", "归平台", "归平台", "留在店", "店可带走"],
        ["治理", "平台定规则", "平台定规则", "无", "街商会 + 公开账本"],
    ]
    table_shape = s.shapes.add_table(len(rows), 5, Inches(0.65), Inches(1.45), Inches(12.0), Inches(4.55))
    table = table_shape.table
    widths = [1.55, 2.45, 2.45, 2.3, 3.25]
    for i, w in enumerate(widths):
        table.columns[i].width = Inches(w)
    for r, row in enumerate(rows):
        table.rows[r].height = Inches(0.62)
        for c, value in enumerate(row):
            cell = table.cell(r, c)
            cell.margin_left = Inches(0.12)
            cell.margin_right = Inches(0.08)
            cell.margin_top = Inches(0.05)
            cell.margin_bottom = Inches(0.05)
            cell.vertical_anchor = MSO_ANCHOR.MIDDLE
            tf = cell.text_frame
            tf.word_wrap = True
            p = tf.paragraphs[0]
            p.alignment = PP_ALIGN.LEFT if c == 0 else PP_ALIGN.CENTER
            run = p.add_run()
            run.text = value
            if r == 0:
                set_font(run, 10.5, WHITE, True)
                cell.fill.solid()
                cell.fill.fore_color.rgb = GREEN if c == 4 else GREEN_DARK
            else:
                set_font(run, 9.8, INK, c == 4, name=FONT)
                cell.fill.solid()
                cell.fill.fore_color.rgb = GREEN_TINT if c == 4 else (WHITE if r % 2 else RGBColor(0xFA, 0xFA, 0xF8))
    add_text(s, 0.65, 6.2, 12.0, 0.3,
             "空位：既给窗口，又给交易，还给治理。本地小程序只是单店工具，仍是孤岛；58 同城实证见附 01–02。", 10.5, GRAY)
    add_footer(s, 10)
    add_notes(s, "不要和淘宝比商品丰富度，不要和美团比投流效率；比的是谁更懂一条街，谁把治理写进制度。")

    # ---------------------------------------------------------------- 11 moat
    s = add_slide(prs)
    add_header(s, "09 / 护城河", "三条护城河，越跑越深")
    moats = [
        ("01", "地理数据", "每条街的供给、需求、口碑，越跑越细；全国平台做不出街道级颗粒度。"),
        ("02", "店铺关系", "客户台账与结算在平台上，店迁移成本高；店越用越离不开。"),
        ("03", "共建治理", "街商会与公开账本形成制度信任；这是话术抄不走的。"),
    ]
    for i, (num, title, body) in enumerate(moats):
        x = 0.65 + i * 4.14
        add_card(s, x, 1.6, 3.8, 3.2, WHITE)
        add_text(s, x + 0.3, 1.8, 0.7, 0.3, num, 11, TERRA, True)
        add_text(s, x + 0.3, 2.15, 3.1, 0.4, title, 20, GREEN, True)
        add_text(s, x + 0.3, 2.75, 3.1, 1.9, body, 12, INK, False, line=1.45)
    add_text(s, 0.65, 5.25, 12.0, 0.4,
             "三者的复利：越用越密，越密越难替代。", 15, GREEN, True)
    add_footer(s, 11)
    add_notes(s, "护城河不是算法，是街区关系与治理制度。算法可以抄，街道关系和账本抄不走。")

    # ---------------------------------------------------------------- 12 governance
    s = add_slide(prs)
    add_header(s, "10 / 治理", "信任不是口号，是三套制度")
    govs = [
        ("街商会", "提案 → 附议 → 2/3 表决 → 公示", "审议预算、费率与规则；平台执行，账本公开。"),
        ("公开账本", "月度收入 / 成本 / 覆盖率", "费率封顶 3%；PDF/CSV 可查；没有真实批次不发布。"),
        ("数据可带走", "客户 / 订单 / 商品导出", "24 小时一次性链接；越权 403；导出留审计。"),
    ]
    for i, (title, steps, body) in enumerate(govs):
        x = 0.65 + i * 4.14
        add_card(s, x, 1.6, 3.8, 3.35, WHITE)
        add_text(s, x + 0.3, 1.8, 3.1, 0.3, f"机制 0{i+1}", 10, TERRA, True)
        add_text(s, x + 0.3, 2.15, 3.1, 0.4, title, 19, GREEN, True)
        add_text(s, x + 0.3, 2.7, 3.1, 0.55, steps, 10.5, TERRA, True, line=1.3)
        add_text(s, x + 0.3, 3.35, 3.1, 1.5, body, 11.5, INK, False, line=1.45)
    add_text(s, 0.65, 5.35, 12.0, 0.4,
             "店主愿意共享数据，平台才留得住店。", 15, GREEN, True)
    add_text(s, 0.65, 5.95, 12.0, 0.3,
             "注：街商会为“商家议事会”简称，与平台名“街商汇”不同。", 9, GRAY)
    add_footer(s, 12)
    add_notes(s, "治理不是成本，是留存与差异化。公开账本和街商会把‘信任’从口号变成制度。")

    # ---------------------------------------------------------------- 13 progress
    s = add_slide(prs)
    add_header(s, "11 / 进展", "产品底座已跑通，进入单街验证")
    add_text(s, 0.65, 1.45, 5.6, 0.3, "已具备", 14, GREEN, True)
    have = ["地图 / 附近店铺", "店铺入驻 / 审核 / 初始化", "多店购物车 / 下单", "POS / 离线 / 交接班",
            "进销存 / 采购 / 盘点", "财务核算 / 月结", "优惠券 / 积分 / 任务券", "街商会 / 公开账本", "集采 / 配额 / 导出"]
    for i, item in enumerate(have):
        y = 1.85 + i * 0.45
        add_text(s, 0.65, y, 0.25, 0.25, "✓", 10, GREEN, True)
        add_text(s, 0.95, y - 0.02, 5.2, 0.3, item, 10.5, INK)
    add_text(s, 6.85, 1.45, 5.6, 0.3, "待补齐", 14, TERRA, True)
    need = ["在线支付 / 退款 / 发票", "商家装修 / 店员权限", "内容审核 / 客服工单",
            "监控 / 备份 / 安全", "地图 / 支付 / 隐私合规决策"]
    for i, item in enumerate(need):
        y = 1.85 + i * 0.45
        add_text(s, 6.85, y, 0.25, 0.25, "—", 10, TERRA, True)
        add_text(s, 7.15, y - 0.02, 5.2, 0.3, item, 10.5, INK)
    add_rect(s, 0.65, 6.05, 12.0, 0.55, GREEN_TINT)
    add_text(s, 0.9, 6.18, 11.5, 0.3,
             "现在：产品底座完成 → 单街试点 → 真实交易 / 首份账本 → 复制。", 10.5, GREEN, True)
    add_footer(s, 13)
    add_notes(s, "诚实地说：产品底座很完整，但真实商户、真实交易、真实账本还在验证。融资的主要用途就是把这段跑通。")

    # ---------------------------------------------------------------- 14 roadmap
    s = add_slide(prs)
    add_header(s, "12 / 路线图", "三步走：先跑通一条街，再复制")
    add_line(s, 0.95, 2.75, 12.3, 2.75, SOFT_GREEN, 2.0)
    phases = [
        ("0–6 个月", "单街闭环", ["20 家店", "首笔真实交易", "首笔集采履约", "首份公开账本"], 1.0),
        ("6–12 个月", "街区密度", ["100 家店", "复购 / 会员", "支付 / 退款 / 发票", "商家成功体系"], 5.1),
        ("12–24 个月", "复制", ["3–5 条街", "治理常态化", "单位经济可复制", "区域运营单元"], 9.2),
    ]
    for i, (period, title, items, x) in enumerate(phases):
        add_circle(s, x + 0.05, 2.6, 0.3, TERRA if i == 0 else GREEN)
        add_text(s, x, 1.75, 3.2, 0.3, period, 10, TERRA if i == 0 else GREEN, True)
        add_text(s, x, 3.05, 3.2, 0.4, title, 17, GREEN, True)
        for j, item in enumerate(items):
            add_text(s, x, 3.55 + j * 0.38, 3.2, 0.3, "·  " + item, 10.5, INK)
    add_text(s, 0.95, 2.82, 1.2, 0.25, "现在", 8, TERRA, True)
    add_rect(s, 0.65, 5.85, 12.0, 0.7, WHITE, LIGHT_GRAY)
    add_text(s, 0.9, 6.0, 11.5, 0.4,
             "硬门槛：没有真实财务批次不发布账本；没有签名的客户端不对外分发。", 10.5, TERRA, True)
    add_footer(s, 14)
    add_notes(s, "路线图不是功能清单，是验证节点。每个阶段都有硬门槛，达不到就不进入下一阶段。")

    # ---------------------------------------------------------------- 15 organization
    s = add_slide(prs)
    add_header(s, "13 / 组织", "产品已有，街区运营待建")
    orgs = [
        ("产品与研发", "现有", "客户端 / 平台 / 店铺 / POS / 财务", GREEN),
        ("街区运营", "待建", "选街 / 地推 / 店主社群 / 小区长", TERRA),
        ("商家成功", "待建", "开店 / 上架 / 培训 / 复购", TERRA),
        ("合规与财务", "待建 / 外部", "支付 / 地图 / 隐私 / 税务", TERRA),
    ]
    for i, (title, status, body, color) in enumerate(orgs):
        x = 0.65 + i * 3.07
        add_card(s, x, 1.6, 2.85, 3.0, WHITE)
        add_text(s, x + 0.22, 1.8, 2.4, 0.3, title, 13, GREEN, True)
        add_pill(s, x + 0.22, 2.2, 0.9, 0.3, status, GREEN_TINT if color == GREEN else RGBColor(0xFB, 0xEA, 0xE8),
                 color, 8.5)
        add_text(s, x + 0.22, 2.75, 2.4, 1.6, body, 11, INK, False, line=1.5)
    add_rect(s, 0.65, 4.95, 12.0, 0.75, GREEN_TINT)
    add_text(s, 0.9, 5.12, 11.5, 0.4,
             "技术支持：街商汇信息技术（威海）有限公司 ｜ 核心成员履历与顾问名单待补充", 10.5, GREEN, True)
    add_text(s, 0.65, 5.95, 12.0, 0.3,
             "融资后优先补齐：街区运营负责人、商家成功团队、支付/合规顾问。", 10, GRAY)
    add_footer(s, 15)
    add_notes(s, "不虚构团队履历。产品与研发已有基础，缺的是街区运营、商家成功与合规能力，这正是融资要补的。")

    # ---------------------------------------------------------------- 16 fundraising
    s = add_slide(prs)
    add_header(s, "14 / 融资", "融资计划：把一条街跑成样板")
    fields = [("轮次", "种子 / 天使（待定）"), ("金额", "【待填】"),
              ("出让比例", "【待填】"), ("估值", "【待填】")]
    for i, (label, value) in enumerate(fields):
        y = 1.55 + i * 0.72
        add_text(s, 0.65, y + 0.12, 1.2, 0.3, label, 10, GRAY, True)
        add_card(s, 1.9, y, 3.7, 0.55, WHITE, MID_GRAY if "待填" in value else LIGHT_GRAY)
        add_text(s, 2.1, y + 0.14, 3.3, 0.3, value, 12, TERRA if "待填" in value else INK, True)
    add_text(s, 0.65, 4.6, 5.0, 0.3, "12 个月目标", 12, GREEN, True)
    goals = ["1 条样板街，20–30 家活跃店", "首笔真实集采履约", "首份经财务核验的公开账本", "支付 / 退款 / 合规闭环"]
    for i, g in enumerate(goals):
        add_text(s, 0.65, 4.93 + i * 0.33, 5.0, 0.3, "·  " + g, 10.5, INK)

    add_text(s, 6.55, 1.55, 5.8, 0.3, "资金用途建议", 12, GREEN, True)
    uses = [("产品与交付", 40, GREEN), ("街区运营", 30, RGBColor(0x2F, 0x7A, 0x4F)),
            ("合规与风控", 20, TERRA), ("储备", 10, RGBColor(0xB4, 0x53, 0x09))]
    x = 6.55
    for label, pct, color in uses:
        w = 5.9 * pct / 100
        add_rect(s, x, 2.0, w, 0.42, color)
        add_text(s, x + 0.05, 2.55, w, 0.3, f"{pct}%", 9, color, True, PP_ALIGN.CENTER)
        x += w
    y = 3.05
    for label, pct, color in uses:
        add_circle(s, 6.55, y, 0.12, color)
        add_text(s, 6.78, y - 0.04, 2.0, 0.25, label, 9.5, INK)
        add_text(s, 8.6, y - 0.04, 0.6, 0.25, f"{pct}%", 9.5, color, True, PP_ALIGN.RIGHT)
        y += 0.38
    add_text(s, 6.55, 4.9, 5.9, 1.1,
             "金额、估值与出让比例待创始人确认；\n本页为沟通框架，不构成投资承诺。",
             9.5, GRAY, False, line=1.4)
    add_rect(s, 0.65, 6.25, 12.0, 0.45, GREEN_TINT)
    add_text(s, 0.9, 6.34, 11.5, 0.25,
             "钱花在三件事：把单街跑通、把合规补齐、把可复制的运营手册写出来。", 10, GREEN, True)
    add_footer(s, 16)
    add_notes(s, "金额与估值留白，避免编造。投资人更关心钱怎么花、12 个月能验证什么。")

    # ---------------------------------------------------------------- 17 risks
    s = add_slide(prs)
    add_header(s, "15 / 风险", "我们先把风险说清楚")
    rows = [
        ["风险", "影响", "应对"],
        ["商户获取成本高", "单街密度起不来", "先服务 20 家；店主转介绍；按街区地推"],
        ["本地消费低频", "复购与留存不足", "集采 / 日用品 / 服务品类；会员与任务工具"],
        ["集采质量与履约", "一次事故伤信任", "供应商准入、留样、赔付、保险与黑名单"],
        ["支付 / 地图 / 隐私合规", "业务被叫停或处罚", "持牌支付或托管；地图合规；PIPL 最小必要"],
        ["关键人与资金", "决策与现金流风险", "双人复核、审计、备份、董事会与预算制"],
    ]
    table_shape = s.shapes.add_table(len(rows), 3, Inches(0.65), Inches(1.45), Inches(12.0), Inches(4.55))
    table = table_shape.table
    widths = [3.0, 3.3, 5.7]
    for i, w in enumerate(widths):
        table.columns[i].width = Inches(w)
    for r, row in enumerate(rows):
        table.rows[r].height = Inches(0.7)
        for c, value in enumerate(row):
            cell = table.cell(r, c)
            cell.margin_left = Inches(0.15)
            cell.margin_right = Inches(0.1)
            cell.margin_top = Inches(0.06)
            cell.margin_bottom = Inches(0.06)
            cell.vertical_anchor = MSO_ANCHOR.MIDDLE
            tf = cell.text_frame
            tf.word_wrap = True
            p = tf.paragraphs[0]
            run = p.add_run()
            run.text = value
            if r == 0:
                set_font(run, 11, WHITE, True)
                cell.fill.solid()
                cell.fill.fore_color.rgb = GREEN_DARK
            else:
                set_font(run, 10, INK, c == 0)
                cell.fill.solid()
                cell.fill.fore_color.rgb = WHITE if r % 2 else RGBColor(0xFA, 0xFA, 0xF8)
    add_text(s, 0.65, 6.2, 12.0, 0.3,
             "这些不是附带事项，是单街模型的一部分；每一项都要有人、有预算、有验收。", 10.5, GRAY)
    add_footer(s, 17)
    add_notes(s, "主动讲风险，比被投资人问出来更好。每条风险都要对应到人、预算和验收。")

    # ---------------------------------------------------------------- 18 closing
    s = add_slide(prs, GREEN)
    add_logo(s, LOGO_LIGHT, 0.7, 0.6, 3.0)
    add_text(s, 0.7, 2.0, 11.8, 0.9,
             "不是又一个电商平台，\n是本地商业的数字街道。", 34, WHITE, True, line=1.35)
    add_text(s, 0.7, 4.35, 11.8, 0.5,
             "让每一家街边小店，都有自己的线上窗口。", 17, RGBColor(0xD1, 0xF0, 0xDD))
    for i, label in enumerate(("地理优先", "店铺为本", "共享共建")):
        add_pill(s, 0.7 + i * 1.75, 5.25, 1.6, 0.42, label, GREEN_DARK, WHITE, 10.5)
    add_text(s, 0.7, 6.55, 6.0, 0.3, "街商汇  ·  2026", 10, RGBColor(0xB8, 0xD8, 0xC5))
    add_text(s, 8.0, 6.55, 4.6, 0.3, "联系人 / 电话 / 邮箱：【待填】", 9, RGBColor(0xB8, 0xD8, 0xC5), False, PP_ALIGN.RIGHT)
    add_notes(s, "收尾回到一句话：本地商业的数字街道。留下联系方式，下一步约单街模型深聊。")

    # ---------------------------------------------------------------- 附录
    add_appendix_58(prs)

    prs.core_properties.title = "街商汇 · 投资人路演"
    prs.core_properties.subject = "本地商业的数字街道"
    prs.core_properties.author = "街商汇信息技术（威海）有限公司"
    prs.core_properties.last_modified_by = "街商汇项目组"
    prs.core_properties.comments = "内部讨论稿，不构成投资承诺；财务数据为模型测算。"

    prs.save(DECK)
    print(DECK)


if __name__ == "__main__":
    build()
