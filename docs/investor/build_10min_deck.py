#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Build the 10-minute investor pitch (11 slides)."""
from __future__ import annotations

import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

from pptx import Presentation
from pptx.dml.color import RGBColor
from pptx.enum.dml import MSO_LINE_DASH_STYLE
from pptx.enum.text import MSO_ANCHOR, PP_ALIGN
from pptx.util import Inches, Pt

from build_investor_deck import (
    CW, GREEN, GREEN_DARK, GREEN_TINT, TERRA, CREAM, WHITE, INK, GRAY,
    LIGHT_GRAY, MID_GRAY, SOFT_GREEN, FONT,
    add_slide, add_text, add_paragraphs, add_bullets, add_card, add_rect,
    add_pill, add_circle, add_line, add_logo, add_header, add_footer,
    add_source, add_notes, metric_card, set_font, MARK, LOGO_DARK, LOGO_LIGHT,
    add_appendix_58,
)

OUT = HERE / "街商汇-投资人路演-10分钟-v1.0.pptx"


def build():
    prs = Presentation()
    prs.slide_width = Inches(13.333)
    prs.slide_height = Inches(7.5)

    # 01 cover
    s = add_slide(prs, CREAM)
    add_circle(s, 8.45, 0.75, 4.35, fill=GREEN_TINT)
    add_logo(s, MARK, 9.0, 1.25, 3.25)
    add_logo(s, LOGO_DARK, 0.65, 0.55, 2.05)
    add_text(s, 0.68, 1.75, 6.6, 0.25, "10-MINUTE PITCH  ·  2026.11", 10, TERRA, True)
    add_text(s, 0.65, 2.0, 6.8, 0.95, "街商汇", 60, GREEN, True)
    add_text(s, 0.68, 3.1, 7.0, 0.55, "本地商业的数字街道", 26, INK, True)
    add_line(s, 0.68, 3.86, 5.9, 3.86, GREEN, 2.0)
    add_text(s, 0.68, 4.05, 5.7, 0.9,
             "以地理信息组织商业，以线下商店为服务对象，\n由商家共享共建的本地商城系统。",
             14.5, INK, False, line=1.45)
    for i, label in enumerate(("地理优先", "店铺为本", "共享共建")):
        add_pill(s, 0.68 + i * 1.55, 5.15, 1.4, 0.38, label, GREEN_TINT, GREEN, 10.5)
    add_text(s, 0.68, 6.45, 7.0, 0.3, "街商汇信息技术（威海）有限公司  ·  技术支持", 9.5, GRAY)
    add_text(s, 9.35, 6.45, 3.3, 0.3, "10 分钟精简版 · 不构成投资承诺", 8.5, GRAY, False, PP_ALIGN.RIGHT)
    add_notes(s, "0:00–0:30。一句话：街商汇是本地商业的数字街道，不是全国货架。")

    # 02 one pager
    s = add_slide(prs)
    add_header(s, "00 / 一页看懂", "一页看懂街商汇")
    cards = [
        ("问题", TERRA, ["进不去：押金、年费、资质、运营门槛", "没窗口：不投流就沉底", "留不住：客户、数据、结算归平台"]),
        ("我们做什么", GREEN, ["地理是主键：街道、社区、附近", "店是客户：主页、台账、结算账户", "共建：街商会 + 公开账本"]),
        ("怎么赚钱", RGBColor(0xB4, 0x53, 0x09), ["工具费 199 元/月/店", "交易服务费 GMV 1%", "集采服务净毛利"]),
    ]
    for i, (title, color, bullets) in enumerate(cards):
        x = 0.65 + i * 4.14
        add_card(s, x, 1.55, 3.8, 3.4, WHITE)
        add_text(s, x + 0.28, 1.75, 3.2, 0.3, title, 17, color, True)
        add_line(s, x + 0.28, 2.15, x + 3.5, 2.15, LIGHT_GRAY, 0.8)
        add_bullets(s, x + 0.28, 2.35, 3.25, 2.3, bullets, 11, INK, 9)
    add_rect(s, 0.65, 5.5, 12.0, 0.62, GREEN)
    add_text(s, 0.9, 5.65, 11.5, 0.3, "一个街道跑通 → 复制下一条街：不靠全国货架，靠街道密度。", 14, WHITE, True)
    add_footer(s, 2)
    add_notes(s, "0:30–1:30。用三列讲完问题、方案、收入；不要展开细节。")

    # 03 problem
    s = add_slide(prs)
    add_header(s, "01 / 问题", "街边小店，被三座山挡住")
    probs = [
        ("01", "进不去", "押金、年费、资质、拍摄、投流、客服，大平台的门槛把小微店挡在门外。"),
        ("02", "没窗口", "全国货架按品类和搜索排序，不投流就没有曝光；邻居看不到这家店。"),
        ("03", "留不住", "客户名单、交易数据、结算账户都在平台；店做大了，客户还是平台的。"),
    ]
    for i, (num, title, body) in enumerate(probs):
        x = 0.65 + i * 4.14
        add_card(s, x, 1.6, 3.8, 3.3, WHITE)
        add_text(s, x + 0.28, 1.78, 1.0, 0.5, num, 28, TERRA, True)
        add_text(s, x + 0.28, 2.4, 3.2, 0.4, title, 19, GREEN, True)
        add_text(s, x + 0.28, 2.9, 3.2, 1.6, body, 11.5, INK, False, line=1.45)
    add_rect(s, 0.65, 5.35, 12.0, 0.72, GREEN_TINT)
    add_text(s, 0.95, 5.53, 11.4, 0.35, "不是店不努力，是组织方式不属于三公里内的生意。", 15, GREEN, True)
    add_footer(s, 3)
    add_notes(s, "1:30–2:30。三座山是结构问题；不要抱怨商家不努力。")

    # 04 opportunity
    s = add_slide(prs)
    add_header(s, "02 / 机会", "机会不在全国货架，在 1 公里生活圈")
    add_paragraphs(s, 0.65, 1.55, 5.6, 4.2, [
        {"text": "地理是主键", "size": 12.5, "color": TERRA, "bold": True, "space_after": 2},
        {"text": "经纬度、街道、社区先于品类与搜索；默认视图是“我周围”。",
         "size": 11.8, "color": INK, "space_after": 12, "line": 1.4},
        {"text": "半径有边界", "size": 12.5, "color": TERRA, "bold": True, "space_after": 2},
        {"text": "1 公里熟悉，3 公里可履约，5 公里是上限。",
         "size": 11.8, "color": INK, "space_after": 12, "line": 1.4},
        {"text": "一个街道一个运营单元", "size": 12.5, "color": TERRA, "bold": True, "space_after": 2},
        {"text": "先做 20 家跑通，再加密到 100 家；每条街复用同一套产品与治理。",
         "size": 11.8, "color": INK, "space_after": 0, "line": 1.4},
    ])
    cx, cy = 9.35, 3.75
    for d in (2.0, 3.5, 5.0):
        add_circle(s, cx - d / 2, cy - d / 2, d, None, SOFT_GREEN, 1.0, MSO_LINE_DASH_STYLE.DASH)
    for label, y in (("5 km", cy - 2.55), ("3 km", cy - 1.8), ("1 km", cy - 1.05)):
        add_rect(s, cx - 0.38, y - 0.03, 0.76, 0.27, CREAM)
        add_text(s, cx - 0.5, y + 0.01, 1.0, 0.25, label, 8.5, GRAY, False, PP_ALIGN.CENTER)
    for px, py in ((8.0, 2.5), (10.6, 2.55), (7.55, 4.8), (11.0, 4.6), (9.4, 5.15)):
        add_circle(s, px, py, 0.28, GREEN)
        add_text(s, px - 0.02, py + 0.04, 0.3, 0.18, "店", 7, WHITE, True, PP_ALIGN.CENTER)
    add_circle(s, cx - 0.1, cy - 0.1, 0.2, TERRA)
    add_text(s, cx + 0.15, cy - 0.1, 1.2, 0.25, "街心", 8.5, TERRA, True)
    add_text(s, cx - 2.0, 6.35, 4.0, 0.3, "示意：一个 1 公里街区 ≈ 100 家店", 9.5, GRAY, False, PP_ALIGN.CENTER)
    add_footer(s, 4)
    add_notes(s, "2:30–3:30。用一条街讲清单街模型，不用全国 TAM。")

    # 05 solution + product
    s = add_slide(prs)
    add_header(s, "03 / 方案与产品", "把店当客户，一条链路跑通")
    sols = [
        ("地理第一", "按街道、社区组织商业；曝光按距离和口碑，不按广告出价。"),
        ("店铺第一", "独立主页、客户台账、结算账户；店做大，客户还是店的。"),
        ("共建第一", "街商会审议预算与费率；公开账本，费率封顶。"),
    ]
    for i, (title, body) in enumerate(sols):
        y = 1.55 + i * 1.12
        add_card(s, 0.65, y, 5.15, 0.98, WHITE)
        add_text(s, 0.88, y + 0.14, 0.45, 0.25, f"0{i+1}", 9.5, TERRA, True)
        add_text(s, 1.35, y + 0.12, 1.35, 0.3, title, 12.5, GREEN, True)
        add_text(s, 2.72, y + 0.13, 2.9, 0.7, body, 9.3, INK, False, line=1.25)

    lanes = [
        ("顾客", ["附近", "店铺主页", "下单 / 订单"], GREEN),
        ("商家", ["入驻", "商品 / POS", "进销存 / 财务"], TERRA),
        ("平台", ["审核", "街商会", "账本 / 集采"], RGBColor(0xB4, 0x53, 0x09)),
    ]
    for row, (label, steps, color) in enumerate(lanes):
        y = 1.55 + row * 1.18
        add_rect(s, 6.2, y, 0.95, 0.6, color)
        add_text(s, 6.2, y + 0.16, 0.95, 0.25, label, 9.5, WHITE, True, PP_ALIGN.CENTER)
        for i, step in enumerate(steps):
            x = 7.35 + i * 1.7
            add_card(s, x, y, 1.45, 0.6, WHITE)
            add_text(s, x + 0.05, y + 0.16, 1.35, 0.25, step, 8.8, INK, True, PP_ALIGN.CENTER)
            if i < 2:
                add_text(s, x + 1.45, y + 0.13, 0.25, 0.25, "→", 10, MID_GRAY, True, PP_ALIGN.CENTER)
    add_text(s, 6.2, 5.15, 6.6, 0.3, "同一套账号与店铺数据，三端贯通。", 10, GRAY)
    add_text(s, 0.65, 5.6, 12.0, 0.3,
             "四条不做：不做全国货架  /  不卖排名  /  不自营  /  不做资金池", 10.5, TERRA, True)
    add_footer(s, 5)
    add_notes(s, "3:30–5:00。左栏讲三个第一，右栏用三条链路证明产品已贯通。")

    # 06 business model
    s = add_slide(prs)
    add_header(s, "04 / 商业模式", "三层收入，合计不超过流水 3%")
    rows = [
        ("01", "基础工具", "199 元 / 月 / 店", "主页、目录、订单、对账", GREEN),
        ("02", "交易服务", "GMV 的 1%", "支付、结算、客服、争议", RGBColor(0x2F, 0x7A, 0x4F)),
        ("03", "集采服务", "采购净毛利", "帮店省 670 元/月，平台留 258 元", TERRA),
    ]
    for i, (num, title, price, desc, color) in enumerate(rows):
        y = 1.6 + i * 1.4
        add_card(s, 0.65, y, 6.7, 1.15, WHITE)
        add_text(s, 0.88, y + 0.15, 0.5, 0.3, num, 9.5, color, True)
        add_text(s, 1.4, y + 0.12, 1.6, 0.35, title, 14, GREEN, True)
        add_text(s, 3.0, y + 0.12, 2.1, 0.35, price, 14, color, True, PP_ALIGN.RIGHT)
        add_text(s, 1.4, y + 0.6, 5.6, 0.3, desc, 9.5, GRAY)
    add_circle(s, 9.75, 1.55, 2.0, GREEN)
    add_text(s, 9.05, 2.1, 3.4, 0.7, "3%", 50, WHITE, True, PP_ALIGN.CENTER)
    add_text(s, 9.05, 2.85, 3.4, 0.3, "费率封顶", 11, GREEN, True, PP_ALIGN.CENTER)
    add_text(s, 7.7, 4.1, 5.1, 0.35, "不参与定价  ·  不卖排名  ·  不自营", 11.5, INK, True, PP_ALIGN.CENTER)
    add_text(s, 7.7, 4.55, 5.1, 0.3, "平台只按成交额与服务收费", 9.5, GRAY, False, PP_ALIGN.CENTER)
    add_footer(s, 6)
    add_notes(s, "5:00–6:00。收入来自店需要的服务，不来自广告；3% 是硬上限。")

    # 07 unit economics + single street
    s = add_slide(prs)
    add_header(s, "05 / 单位经济与单街", "一家店 529 元，一条街 175 万")
    metric_card(s, 0.65, 1.55, 2.65, 1.3, "单店月 GMV（假设）", "10 万元", "测算口径")
    metric_card(s, 3.42, 1.55, 2.65, 1.3, "商家月费", "1,199 元", "199 + 1,000")
    metric_card(s, 0.65, 3.0, 2.65, 1.3, "集采月省", "670 元", "按净毛利口径")
    metric_card(s, 3.42, 3.0, 2.65, 1.3, "商家净成本", "529 元", "占 GMV 0.53%", TERRA)

    total = 1457
    x0, y0, wbar, hbar = 6.75, 2.15, 5.8, 0.62
    segments = [(199, RGBColor(0x8F, 0xB5, 0x9E)), (1000, GREEN), (258, TERRA)]
    x = x0
    for value, color in segments:
        wseg = wbar * value / total
        add_rect(s, x, y0, wseg, hbar, color)
        x += wseg
    add_text(s, x0, 1.7, wbar, 0.3, "平台月收入 1,457 元 / 店", 11.5, GREEN, True)
    add_text(s, x0, 2.85, wbar, 0.25, "199 工具   +   1,000 交易   +   258 集采净毛利", 8.8, GRAY)
    add_text(s, x0, 3.25, wbar, 0.3, "take rate 1.46%  /  3% 上限", 11.5, TERRA, True)
    add_rect(s, x0, 3.7, wbar, 0.16, LIGHT_GRAY)
    add_rect(s, x0, 3.7, wbar * 1.46 / 3, 0.16, TERRA)
    add_text(s, x0, 4.2, 5.8, 0.5, "100 店 × 1,457 元/月 × 12 = 174.8 万元/年", 13.5, GREEN, True)
    add_text(s, x0, 4.7, 5.8, 0.3, "复制 10 条街 ≈ 1,750 万元/年收入上限", 9.5, GRAY)
    add_rect(s, 0.65, 5.55, 12.0, 0.6, GREEN_TINT)
    add_text(s, 0.9, 5.7, 11.5, 0.3,
             "商家净成本 = 199 + 1,000 − 670 = 529 元；平台收入 = 199 + 1,000 + 258 = 1,457 元", 10, GREEN, True)
    add_source(s, "模型假设：单店月 GMV 10 万元；工具费 199 元/月；交易服务费 1%；集采月省 670 元、平台净毛利 258 元。仅为测算，待试点校准。", 6.55)
    add_footer(s, 7)
    add_notes(s, "6:00–7:30。核心算术：商家净成本 0.53%，平台 take rate 1.46%，都在 3% 红线内。")

    # 08 competition + moat
    s = add_slide(prs)
    add_header(s, "06 / 竞争与护城河", "空位：既给窗口，又给交易，还给治理")
    rows = [
        ["维度", "全国货架", "流量平台", "街商汇"],
        ["组织方式", "品类 + 搜索", "投流 + 排名", "地理 + 街道"],
        ["店的位置", "供应商", "租户", "主人之一"],
        ["怎么收费", "广告 / 佣金", "广告 / 佣金", "工具 + 交易 + 集采"],
        ["数据归属", "归平台", "归平台", "店可带走"],
    ]
    table_shape = s.shapes.add_table(len(rows), 4, Inches(0.65), Inches(1.5), Inches(7.5), Inches(3.9))
    table = table_shape.table
    for i, w in enumerate((1.4, 1.9, 1.9, 2.3)):
        table.columns[i].width = Inches(w)
    for r, row in enumerate(rows):
        table.rows[r].height = Inches(0.62)
        for c, value in enumerate(row):
            cell = table.cell(r, c)
            cell.margin_left = Inches(0.1)
            cell.margin_right = Inches(0.06)
            cell.margin_top = Inches(0.04)
            cell.margin_bottom = Inches(0.04)
            cell.vertical_anchor = MSO_ANCHOR.MIDDLE
            p = cell.text_frame.paragraphs[0]
            p.alignment = PP_ALIGN.LEFT if c == 0 else PP_ALIGN.CENTER
            run = p.add_run()
            run.text = value
            if r == 0:
                set_font(run, 9.5, WHITE, True)
                cell.fill.solid()
                cell.fill.fore_color.rgb = GREEN if c == 3 else GREEN_DARK
            else:
                set_font(run, 9, INK, c == 3)
                cell.fill.solid()
                cell.fill.fore_color.rgb = GREEN_TINT if c == 3 else (WHITE if r % 2 else RGBColor(0xFA, 0xFA, 0xF8))

    add_text(s, 8.55, 1.55, 4.0, 0.3, "三条护城河", 12, GREEN, True)
    moats = [("地理数据", "每条街的供给、需求、口碑"), ("店铺关系", "客户台账 + 结算，迁移成本高"), ("共建治理", "街商会 + 账本，制度信任")]
    for i, (title, body) in enumerate(moats):
        y = 1.95 + i * 1.25
        add_card(s, 8.55, y, 4.15, 1.05, WHITE)
        add_text(s, 8.75, y + 0.14, 1.4, 0.3, title, 11.5, GREEN, True)
        add_text(s, 10.15, y + 0.16, 2.35, 0.7, body, 8.8, GRAY, False, line=1.3)
    add_text(s, 0.65, 5.8, 12.0, 0.3,
             "本地小程序只是单店工具，仍是孤岛；全国平台做不出街道级颗粒度；58 同城实证见附 01–02。", 9.8, GRAY)
    add_footer(s, 8)
    add_notes(s, "7:30–8:30。不和全国货架比丰富度；比谁更懂一条街，谁把治理写进制度。")

    # 09 progress + roadmap
    s = add_slide(prs)
    add_header(s, "07 / 进展与路线图", "底座已跑通，先跑一条街")
    add_text(s, 0.65, 1.5, 2.8, 0.3, "已具备", 12, GREEN, True)
    have = ["地图 / 附近", "入驻 / 审核", "多店下单", "POS / 交班", "进销存 / 财务", "街商会 / 账本"]
    for i, item in enumerate(have):
        y = 1.88 + i * 0.42
        add_text(s, 0.65, y, 0.22, 0.22, "✓", 9, GREEN, True)
        add_text(s, 0.9, y - 0.02, 2.6, 0.28, item, 9.5, INK)
    add_text(s, 3.55, 1.5, 2.9, 0.3, "待补齐", 12, TERRA, True)
    need = ["支付 / 退款 / 发票", "装修 / 店员权限", "审核 / 客服工单", "监控 / 备份 / 安全", "地图 / 隐私合规"]
    for i, item in enumerate(need):
        y = 1.88 + i * 0.42
        add_text(s, 3.55, y, 0.22, 0.22, "—", 9, TERRA, True)
        add_text(s, 3.8, y - 0.02, 2.8, 0.28, item, 9.5, INK)

    add_text(s, 7.1, 1.5, 5.4, 0.3, "三步走", 12, GREEN, True)
    phases = [
        ("0–6 个月", "单街闭环", "20 家店 / 首笔交易 / 首份账本"),
        ("6–12 个月", "街区密度", "100 家店 / 支付退款 / 复购"),
        ("12–24 个月", "复制", "3–5 条街 / 治理常态化"),
    ]
    for i, (period, title, body) in enumerate(phases):
        y = 1.95 + i * 1.15
        add_circle(s, 7.1, y + 0.05, 0.18, TERRA if i == 0 else GREEN)
        add_text(s, 7.4, y - 0.02, 1.35, 0.25, period, 8.5, TERRA if i == 0 else GREEN, True)
        add_text(s, 7.4, y + 0.25, 1.6, 0.3, title, 12, GREEN, True)
        add_text(s, 9.0, y + 0.02, 3.4, 0.3, body, 9.3, INK)
    add_rect(s, 0.65, 5.55, 12.0, 0.55, WHITE, LIGHT_GRAY)
    add_text(s, 0.9, 5.67, 11.5, 0.3,
             "硬门槛：没有真实财务批次不发布账本；没有签名的客户端不对外分发。", 9.8, TERRA, True)
    add_footer(s, 9)
    add_notes(s, "8:30–9:15。产品底座完整，但真实商户、交易、账本还在验证；融资就是补这一段。")

    # 10 funding + risks
    s = add_slide(prs)
    add_header(s, "08 / 融资与风险", "融资：把一条街跑成样板")
    fields = [("轮次", "种子 / 天使", 1.55), ("金额", "【待填】", 2.15),
              ("出让比例", "【待填】", 2.75), ("估值", "【待填】", 3.35)]
    for label, value, y in fields:
        add_text(s, 0.65, y + 0.13, 0.9, 0.25, label, 8.5, GRAY, True)
        add_card(s, 1.55, y, 3.6, 0.48, WHITE, MID_GRAY if "待填" in value else LIGHT_GRAY)
        add_text(s, 1.72, y + 0.13, 3.3, 0.25, value, 9.5, TERRA if "待填" in value else INK, True)
    add_text(s, 0.65, 4.0, 5.0, 0.3, "12 个月目标", 10.5, GREEN, True)
    goals = ["1 条样板街，20–30 家活跃店", "首笔真实集采 / 首份公开账本", "支付 / 退款 / 合规闭环"]
    for i, g in enumerate(goals):
        add_text(s, 0.65, 4.35 + i * 0.38, 5.2, 0.3, "·  " + g, 9.5, INK)

    add_text(s, 6.5, 1.5, 5.9, 0.3, "三个必须过的坎", 10.5, TERRA, True)
    risks = [("商户获取", "先服务 20 家，店主转介绍"), ("合规", "持牌支付 / 托管，地图与隐私合规"), ("集采履约", "供应商准入、留样、赔付")]
    for i, (title, body) in enumerate(risks):
        y = 1.9 + i * 1.0
        add_card(s, 6.5, y, 5.9, 0.85, WHITE)
        add_text(s, 6.7, y + 0.14, 1.2, 0.3, title, 9.5, TERRA, True)
        add_text(s, 7.9, y + 0.14, 4.3, 0.5, body, 8.8, INK, False, line=1.2)
    add_text(s, 6.5, 4.85, 5.9, 0.3, "资金用途建议", 9.5, GREEN, True)
    uses = [("产品", 40, GREEN), ("运营", 30, RGBColor(0x2F, 0x7A, 0x4F)), ("合规", 20, TERRA), ("储备", 10, RGBColor(0xB4, 0x53, 0x09))]
    x = 6.5
    for label, pct, color in uses:
        w = 5.9 * pct / 100
        add_rect(s, x, 5.2, w, 0.3, color)
        add_text(s, x + 0.03, 5.53, w, 0.22, f"{pct}%", 7.5, color, True, PP_ALIGN.CENTER)
        x += w
    add_text(s, 0.65, 6.2, 12.0, 0.3,
             "金额、估值与出让比例待创始人确认；本页为沟通框架，不构成投资承诺。", 8.5, GRAY)
    add_footer(s, 10)
    add_notes(s, "9:15–10:00。钱花在三件事：单街跑通、合规补齐、运营手册；风险主动讲。")

    # 11 closing
    s = add_slide(prs, GREEN)
    add_logo(s, LOGO_LIGHT, 0.7, 0.6, 3.0)
    add_text(s, 0.7, 2.0, 11.8, 0.9,
             "不是又一个电商平台，\n是本地商业的数字街道。", 34, WHITE, True, line=1.35)
    add_text(s, 0.7, 4.35, 11.8, 0.5, "让每一家街边小店，都有自己的线上窗口。", 17, RGBColor(0xD1, 0xF0, 0xDD))
    for i, label in enumerate(("地理优先", "店铺为本", "共享共建")):
        add_pill(s, 0.7 + i * 1.75, 5.25, 1.6, 0.42, label, GREEN_DARK, WHITE, 10.5)
    add_text(s, 0.7, 6.55, 6.0, 0.3, "街商汇  ·  2026", 10, RGBColor(0xB8, 0xD8, 0xC5))
    add_text(s, 8.0, 6.55, 4.6, 0.3, "联系人 / 电话 / 邮箱：【待填】", 9, RGBColor(0xB8, 0xD8, 0xC5), False, PP_ALIGN.RIGHT)
    add_notes(s, "10:00–10:30。收尾一句话，留下联系方式，约单街模型深聊。")

    # 附录（备用页，不计入 10 分钟）
    add_appendix_58(prs)

    prs.core_properties.title = "街商汇 · 投资人路演（10 分钟精简版）"
    prs.core_properties.subject = "本地商业的数字街道"
    prs.core_properties.author = "街商汇信息技术（威海）有限公司"
    prs.core_properties.last_modified_by = "街商汇项目组"
    prs.core_properties.comments = "10 分钟精简版；财务数据为模型测算，不构成投资承诺。"
    prs.save(str(OUT))
    print(OUT)


if __name__ == "__main__":
    build()
