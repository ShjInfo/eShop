# -*- coding: utf-8 -*-
"""生成《卡券结算模型_v1.xlsx》——三个月券种配比 + 费率表 + 商家月度账单样例。"""

from openpyxl import Workbook
from openpyxl.styles import Font, PatternFill, Alignment, Border, Side
from openpyxl.utils import get_column_letter

OUT = r"D:\netmaui\eShop\卡券结算模型_v1.xlsx"

F = "微软雅黑"
title_font = Font(name=F, size=16, bold=True, color="1F3864")
sub_font = Font(name=F, size=9, color="595959")
h1_font = Font(name=F, size=11, bold=True, color="FFFFFF")
h1_fill = PatternFill("solid", fgColor="1F3864")
h2_font = Font(name=F, size=10, bold=True, color="1F3864")
h2_fill = PatternFill("solid", fgColor="D9E2F3")
body = Font(name=F, size=10)
body_s = Font(name=F, size=9)
bold = Font(name=F, size=10, bold=True)
red = Font(name=F, size=10, color="C00000", bold=True)
green_font = Font(name=F, size=10, bold=True, color="375623")
input_fill = PatternFill("solid", fgColor="FFF2CC")
result_fill = PatternFill("solid", fgColor="E2EFDA")
warn_fill = PatternFill("solid", fgColor="FCE4D6")
total_fill = PatternFill("solid", fgColor="F2F2F2")
thin = Side(style="thin", color="BFBFBF")
border = Border(left=thin, right=thin, top=thin, bottom=thin)
center = Alignment(horizontal="center", vertical="center", wrap_text=True)
left = Alignment(horizontal="left", vertical="center", wrap_text=True)
right = Alignment(horizontal="right", vertical="center")

MONEY = '#,##0.00'
MONEY0 = '#,##0'
PCT = '0.0%'
NUM = '#,##0'


def put(ws, r, c, v, font=body, fill=None, fmt=None, align=None, bd=True):
    cell = ws.cell(row=r, column=c, value=v)
    cell.font = font
    if fill is not None:
        cell.fill = fill
    if fmt is not None:
        cell.number_format = fmt
    if align is not None:
        cell.alignment = align
    if bd:
        cell.border = border
    return cell


def section(ws, r, text, last_col=8):
    ws.merge_cells(start_row=r, start_column=1, end_row=r, end_column=last_col)
    c = ws.cell(row=r, column=1, value=text)
    c.font = h1_font
    c.fill = h1_fill
    c.alignment = left
    for i in range(1, last_col + 1):
        ws.cell(row=r, column=i).fill = h1_fill


wb = Workbook()

# ---------------------------------------------------------------- 0 说明
ws = wb.active
ws.title = "0_说明"
ws.sheet_view.showGridLines = False
ws.column_dimensions["A"].width = 22
ws.column_dimensions["B"].width = 96

ws.merge_cells("A1:B1")
c = ws["A1"]
c.value = "卡券结算模型 v1"
c.font = title_font
c.alignment = left

ws.merge_cells("A2:B2")
ws["A2"].value = "三个月券种配比 · 费率表 · 商家月度账单样例（参数可改，结果自动重算）"
ws["A2"].font = sub_font
ws["A2"].alignment = left

rows = [
    ("", ""),
    ("颜色约定", ""),
    ("黄底", "可改参数，改这里"),
    ("白底", "公式，自动算，不用动"),
    ("绿底", "关键结果"),
    ("红字", "负值或亏损，需要盯"),
    ("", ""),
    ("三个阶段的设计意图", ""),
    ("第 1 个月 · 验证期", "只跑新客券 + 小规模满减。先证明“券能带来增量”，而不是先证明“券能打折”。"),
    ("第 2 个月 · 扩张期", "加频次券。用“额外一单”的低成本换复购，单笔净收益最高的券种之一。"),
    ("第 3 个月 · 优化期", "加时段券、品类券，并留一小部分平铺老客券做对照，验证任务券确实比平铺券赚钱。"),
    ("", ""),
    ("怎么用", ""),
    ("第 1 步", "改“1_参数”页黄底单元格（客单价、毛利率、发行量、核销率、折扣、费率）。"),
    ("第 2 步", "“2_券种配比”“3_费率表”“4_商家账单”“5_平台测算”“6_通用层”会自动重算。"),
    ("第 3 步", "盯三个数：商家净效果是否为正；平台保本店数是否可接受；平铺券那一行是否在亏。"),
    ("", ""),
    ("三条必须记住的假设", ""),
    ("假设一", "增量收入只对“新客 / 提客单 / 额外一单 / 闲时单 / 清库存”计入；平铺老客券不计增量，纯让利。"),
    ("假设二", "服务费按券种分别计价，不再用统一的“折扣额 × 20%”。"),
    ("假设三", "未计获客成本、BD 人力、坏账、平台补贴和税。这些要单独加。"),
    ("", ""),
    ("两层结构", "通用层（浅，2–5%，全平台）负责留存与日常触达；店券层（深，15–30%，单店）负责拉新和利润。详见“6_通用层”。"),
    ("一句话", "老客能用券不是问题，“每单自动减”才是问题。任务券让老客照样能用，但每一张都绑定一个增量动作。"),
]
r = 4
for a, b in rows:
    if a and not b:
        ws.merge_cells(start_row=r, start_column=1, end_row=r, end_column=2)
        put(ws, r, 1, a, font=h2_font, fill=h2_fill, align=left)
        ws.cell(row=r, column=2).fill = h2_fill
    elif a or b:
        put(ws, r, 1, a, font=bold, align=left)
        put(ws, r, 2, b, font=body, align=left)
    r += 1

ws.merge_cells(start_row=r + 1, start_column=1, end_row=r + 1, end_column=2)
ws.cell(row=r + 1, column=1, value="示例数据仅用于结构演示，实际参数请以门店真实经营数据替换。").font = sub_font

# ---------------------------------------------------------------- 1 参数
p = wb.create_sheet("1_参数")
p.sheet_view.showGridLines = False
p.column_dimensions["A"].width = 26
for col in "BCDEFGHIJKLMN":
    p.column_dimensions[col].width = 12.5

p.merge_cells("A1:N1")
p["A1"].value = "参数表（黄底可改，其余自动算）"
p["A1"].font = title_font
p["A1"].alignment = left

section(p, 3, "一、门店经营参数", 4)
params1 = [
    (4, "客单价 P（元）", 100, MONEY0),
    (5, "毛利率 m", 0.50, PCT),
    (6, "单笔商品成本（元）", "=B4*(1-B5)", MONEY0),
    (7, "月新客数（人）", 200, NUM),
    (8, "月老客单数（单）", 800, NUM),
    (9, "月订单总数（单）", "=B7+B8", NUM),
    (10, "月 GMV（元）", "=B9*B4", MONEY0),
    (11, "闲时边际成本（元/单）", 30, MONEY0),
    (12, "清库存边际成本（元/单）", 20, MONEY0),
    (13, "满减基线客单 B（元）", 150, MONEY0),
    (14, "满减门槛 X（元）", 200, MONEY0),
]
for row, label, val, fmt in params1:
    put(p, row, 1, label, align=left)
    is_formula = isinstance(val, str)
    put(p, row, 2, val, font=(body if is_formula else bold), fill=(None if is_formula else input_fill), fmt=fmt, align=right)

section(p, 16, "二、平台成本参数", 4)
params2 = [
    (17, "平台月固定成本（元）", 300000, MONEY0),
    (18, "单店月服务成本（元）", 400, MONEY0),
    (19, "商家月费（元/月）", 399, MONEY0),
]
for row, label, val, fmt in params2:
    put(p, row, 1, label, align=left)
    put(p, row, 2, val, font=bold, fill=input_fill, fmt=fmt, align=right)

section(p, 21, "三、券种参数（B–D 列是三个月发行量）", 14)
heads = ["券型", "第1月发行", "第2月发行", "第3月发行", "核销率", "单笔抵扣",
         "单笔增量收入", "单笔增量成本", "单笔计费基数", "计费方式", "费率",
         "单笔增量毛利", "单笔服务费", "单笔商家净"]
for i, h in enumerate(heads, start=1):
    put(p, 22, i, h, font=h2_font, fill=h2_fill, align=center)

V_ROW0 = 23
vouchers = [
    # 名称, M1, M2, M3, 核销率, 单笔抵扣, G公式, H公式, I公式, 计费方式, 费率
    ("新客首单券", 200, 200, 200, 0.80, 20,  "=B4", "=B6", "=G23", "元/笔", 10),
    ("满减券",     100, 150, 200, 0.60, 20,  "=B14-B13", "=(B14-B13)*(1-B5)", "=G24", "%GMV", 0.08),
    ("频次券",     0,   100, 150, 0.50, 20,  "=B4", "=B6", "=G25", "%GMV", 0.10),
    ("时段券",     0,   0,   100, 0.40, 30,  "=B4", "=B11", "=G26", "%GMV", 0.08),
    ("品类券",     0,   0,   80,  0.40, 30,  "=B4", "=B12", "=G27", "%GMV", 0.06),
    ("平铺老客券", 0,   0,   200, 0.50, 4,   "=0", "=0", "=B4-F28", "%GMV", 0.005),
]
for i, (name, m1, m2, m3, rr, disc, g_f, h_f, i_f, mode, rate) in enumerate(vouchers):
    r = V_ROW0 + i
    put(p, r, 1, name, align=left)
    put(p, r, 2, m1, font=bold, fill=input_fill, fmt=NUM, align=right)
    put(p, r, 3, m2, font=bold, fill=input_fill, fmt=NUM, align=right)
    put(p, r, 4, m3, font=bold, fill=input_fill, fmt=NUM, align=right)
    put(p, r, 5, rr, font=bold, fill=input_fill, fmt=PCT, align=right)
    put(p, r, 6, disc, font=bold, fill=input_fill, fmt=MONEY0, align=right)
    put(p, r, 7, g_f, fmt=MONEY, align=right)
    put(p, r, 8, h_f, fmt=MONEY, align=right)
    put(p, r, 9, i_f, fmt=MONEY, align=right)
    put(p, r, 10, mode, align=center)
    put(p, r, 11, rate, font=bold, fill=input_fill, fmt=('0.00%' if mode == "%GMV" else MONEY0), align=right)
    put(p, r, 12, f"=G{r}-H{r}-F{r}", fmt=MONEY, align=right, fill=result_fill)
    put(p, r, 13, f'=IF(J{r}="元/笔",K{r},I{r}*K{r})', fmt=MONEY, align=right, fill=result_fill)
    put(p, r, 14, f"=L{r}-M{r}", fmt=MONEY, align=right, fill=result_fill)

section(p, 30, "四、旧方案对照参数（通用 20% 券）", 4)
params3 = [
    (31, "旧方案折扣", 0.20, PCT),
    (32, "旧方案券核销率（占订单）", 0.60, PCT),
]
for row, label, val, fmt in params3:
    put(p, row, 1, label, align=left)
    put(p, row, 2, val, font=bold, fill=input_fill, fmt=fmt, align=right)

p.merge_cells("A34:N34")
p["A34"].value = ("说明：第 6 行、第 9 行、第 10 行、第 12–14 列是公式；第 7–9 列按券种分别定义“增量的定义”，"
                  "所以新客券的增量收入 = 客单价，满减券 = 门槛−基线，平铺券 = 0。")
p["A34"].font = sub_font
p["A34"].alignment = left

# ---------------------------------------------------------------- 2 券种配比
q = wb.create_sheet("2_券种配比")
q.sheet_view.showGridLines = False
q.column_dimensions["A"].width = 21
q.column_dimensions["B"].width = 15
for col in "CDEFGHIJKLMNO":
    q.column_dimensions[col].width = 11.5

q.merge_cells("A1:O1")
q["A1"].value = "三个月券种配比：发行 → 核销 → 让利 → 增量 → 服务费 → 商家净效果"
q["A1"].font = title_font
q["A1"].alignment = left

heads = ["月份", "券型", "发行量", "核销率", "核销笔数", "单笔抵扣", "让利额",
         "增量收入", "增量成本", "增量毛利", "计费基数", "计费方式", "费率", "服务费", "商家净效果"]
for i, h in enumerate(heads, start=1):
    put(q, 4, i, h, font=h2_font, fill=h2_fill, align=center)
q.freeze_panes = "C5"

months = [
    ("第 1 个月\n验证期", 5, 11, 2),
    ("第 2 个月\n扩张期", 12, 18, 3),
    ("第 3 个月\n优化期", 19, 25, 4),
]
for label, first, sub, pcol in months:
    pletter = get_column_letter(pcol)
    for i in range(6):
        r = first + i
        pr = V_ROW0 + i
        put(q, r, 2, vouchers[i][0], align=left)
        put(q, r, 3, f"='1_参数'!{pletter}{pr}", fmt=NUM, align=right)
        put(q, r, 4, f"='1_参数'!E{pr}", fmt=PCT, align=right)
        put(q, r, 5, f"=C{r}*D{r}", fmt=NUM, align=right)
        put(q, r, 6, f"='1_参数'!F{pr}", fmt=MONEY0, align=right)
        put(q, r, 7, f"=E{r}*F{r}", fmt=MONEY, align=right)
        put(q, r, 8, f"=E{r}*'1_参数'!G{pr}", fmt=MONEY, align=right)
        put(q, r, 9, f"=E{r}*'1_参数'!H{pr}", fmt=MONEY, align=right)
        put(q, r, 10, f"=H{r}-I{r}-G{r}", fmt=MONEY, align=right, fill=result_fill)
        put(q, r, 11, f"=E{r}*'1_参数'!I{pr}", fmt=MONEY, align=right)
        put(q, r, 12, f"='1_参数'!J{pr}", align=center)
        put(q, r, 13, f"='1_参数'!K{pr}", fmt=('0.00%' if vouchers[i][9] == "%GMV" else MONEY0), align=right)
        put(q, r, 14, f"=E{r}*'1_参数'!M{pr}", fmt=MONEY, align=right)
        put(q, r, 15, f"=J{r}-N{r}", fmt=MONEY, align=right, fill=result_fill)

    put(q, sub, 2, "小计", font=bold, fill=total_fill, align=left)
    for col, fmt in [(3, NUM), (5, NUM), (7, MONEY), (8, MONEY), (9, MONEY), (10, MONEY), (14, MONEY), (15, MONEY)]:
        L = get_column_letter(col)
        put(q, sub, col, f"=SUM({L}{first}:{L}{first+5})", font=bold, fill=total_fill, fmt=fmt, align=right)
    for col in (4, 6, 11, 12, 13):
        put(q, sub, col, None, fill=total_fill)

    q.merge_cells(start_row=first, start_column=1, end_row=sub, end_column=1)
    mc = q.cell(row=first, column=1, value=label)
    mc.font = bold
    mc.alignment = center
    mc.fill = h2_fill

# 三个月汇总
section(q, 27, "三个月汇总", 8)
sheads = ["指标", "第 1 个月", "第 2 个月", "第 3 个月", "单位/说明"]
for i, h in enumerate(sheads, start=1):
    put(q, 28, i, h, font=h2_font, fill=h2_fill, align=center)

sum_rows = [
    ("券核销笔数", "=E11", "=E18", "=E25", NUM, "笔"),
    ("券面抵扣（让利）", "=G11", "=G18", "=G25", MONEY, "元"),
    ("增量收入", "=H11", "=H18", "=H25", MONEY, "元"),
    ("增量毛利", "=J11", "=J18", "=J25", MONEY, "元"),
    ("平台服务费", "=N11", "=N18", "=N25", MONEY, "元"),
    ("商家月费", "='1_参数'!$B$19", "='1_参数'!$B$19", "='1_参数'!$B$19", MONEY, "元"),
    ("平台收入合计", "=B33+B34", "=C33+C34", "=D33+D34", MONEY, "元"),
    ("商家净收益（扣月费）", "=B32-B33-B34", "=C32-C33-C34", "=D32-D33-D34", MONEY, "元"),
    ("平台收入 / GMV", "=B35/'1_参数'!$B$10", "=C35/'1_参数'!$B$10", "=D35/'1_参数'!$B$10", PCT, "%"),
]
r = 29
for label, f1, f2, f3, fmt, unit in sum_rows:
    put(q, r, 1, label, align=left)
    put(q, r, 2, f1, fmt=fmt, align=right, fill=result_fill)
    put(q, r, 3, f2, fmt=fmt, align=right, fill=result_fill)
    put(q, r, 4, f3, fmt=fmt, align=right, fill=result_fill)
    put(q, r, 5, unit, font=body_s, align=center)
    r += 1

# 旧方案 vs 新方案
section(q, 39, "旧方案 vs 新方案（第 3 个月，同一家月流水 10 万的店）", 9)
cheads = ["项目", "旧方案（通用 20% 券）", "新方案（任务券组合）", "差额（新−旧）"]
for i, h in enumerate(cheads, start=1):
    put(q, 40, i, h, font=h2_font, fill=h2_fill, align=center)

put(q, 41, 1, "券核销笔数", align=left)
put(q, 41, 2, "='1_参数'!B9*'1_参数'!B32", fmt=NUM, align=right)
put(q, 41, 3, "=E25", fmt=NUM, align=right)
put(q, 41, 4, "=C41-B41", fmt=NUM, align=right)

put(q, 42, 1, "券面抵扣（让利）", align=left)
put(q, 42, 2, "=B41*'1_参数'!F23", fmt=MONEY, align=right)
put(q, 42, 3, "=G25", fmt=MONEY, align=right)
put(q, 42, 4, "=C42-B42", fmt=MONEY, align=right)

put(q, 43, 1, "平台服务费", align=left)
put(q, 43, 2, "=B42*'1_参数'!B31", fmt=MONEY, align=right)
put(q, 43, 3, "=N25", fmt=MONEY, align=right)
put(q, 43, 4, "=C43-B43", fmt=MONEY, align=right)

put(q, 44, 1, "增量毛利", align=left)
put(q, 44, 2, "='1_参数'!B7*('1_参数'!B4*(1-'1_参数'!B31)-'1_参数'!B6)-(B41-'1_参数'!B7)*'1_参数'!B4*'1_参数'!B31", fmt=MONEY, align=right)
put(q, 44, 3, "=J25", fmt=MONEY, align=right)
put(q, 44, 4, "=C44-B44", fmt=MONEY, align=right)

put(q, 45, 1, "商家净收益", align=left)
put(q, 45, 2, "=B44-B43", fmt=MONEY, align=right, fill=result_fill)
put(q, 45, 3, "=J25-N25-'1_参数'!B19", fmt=MONEY, align=right, fill=result_fill)
put(q, 45, 4, "=C45-B45", fmt=MONEY, align=right, fill=result_fill)

put(q, 46, 1, "平台收入", align=left)
put(q, 46, 2, "=B43", fmt=MONEY, align=right, fill=result_fill)
put(q, 46, 3, "=N25+'1_参数'!B19", fmt=MONEY, align=right, fill=result_fill)
put(q, 46, 4, "=C46-B46", fmt=MONEY, align=right, fill=result_fill)

q.merge_cells("A48:O48")
q["A48"].value = ("读法：旧方案的让利更大（20% 打给所有人），但增量毛利是负的——因为老客本来就要来；"
                  "新方案让利更小，增量毛利为正。差额那一列就是“把券从折扣改成任务”赚回来的钱。")
q["A48"].font = sub_font
q["A48"].alignment = left
q.row_dimensions[48].height = 30

# ---------------------------------------------------------------- 3 费率表
f = wb.create_sheet("3_费率表")
f.sheet_view.showGridLines = False
f.column_dimensions["A"].width = 15
f.column_dimensions["B"].width = 23
f.column_dimensions["C"].width = 17
for col in "DEFGHIJ":
    f.column_dimensions[col].width = 13
f.column_dimensions["K"].width = 38

f.merge_cells("A1:J1")
f["A1"].value = "费率表：为什么每种券的费率不一样"
f["A1"].font = title_font
f["A1"].alignment = left

fheads = ["券型", "计费基数", "合同费率", "单笔抵扣", "单笔增量毛利",
          "单笔服务费", "单笔商家净", "净/毛利", "健康度", "费率上限", "适用说明"]
for i, h in enumerate(fheads, start=1):
    put(f, 4, i, h, font=h2_font, fill=h2_fill, align=center)

rate_meta = [
    ("新客首单券", "每个核销新客", "10 元/人", "商家最容易接受：带来的是一个真新客"),
    ("满减券",     "增量 GMV（门槛−基线）", "8%", "商家较接受，但门槛必须显著高于基线客单"),
    ("频次券",     "增量 GMV（额外一单）", "10%", "商家最容易接受：额外一单的边际毛利最高"),
    ("时段券",     "增量 GMV（闲时单）", "8%", "商家很接受：闲时桌椅空着也是空着"),
    ("品类券",     "增量 GMV（指定 SKU）", "6%", "商家较接受，前提是不蚕食正价品"),
    ("平铺老客券", "券后 GMV", "0.5%", "对照用：没有增量，每单都在亏，只留极小比例做验证"),
]
for i, (name, base, rate, note) in enumerate(rate_meta):
    r = 5 + i
    pr = V_ROW0 + i
    put(f, r, 1, name, align=left)
    put(f, r, 2, base, font=body_s, align=left)
    put(f, r, 3, rate, align=center)
    put(f, r, 4, f"='1_参数'!F{pr}", fmt=MONEY0, align=right)
    put(f, r, 5, f"='1_参数'!L{pr}", fmt=MONEY, align=right)
    put(f, r, 6, f"='1_参数'!M{pr}", fmt=MONEY, align=right)
    put(f, r, 7, f"='1_参数'!N{pr}", fmt=MONEY, align=right, fill=result_fill)
    put(f, r, 8, f'=IF(E{r}<=0,"—",G{r}/E{r})', fmt=PCT, align=right)
    put(f, r, 9, f'=IF(G{r}<0,"亏损",IF(H{r}<0.3,"偏薄",IF(H{r}<0.6,"可接受","健康")))', align=center)
    put(f, r, 10, f"=MAX(0,E{r})", fmt=MONEY, align=right)
    put(f, r, 11, note, font=body_s, align=left)
    f.merge_cells(start_row=r, start_column=11, end_row=r, end_column=11)

for i in range(6):
    r = 5 + i
    v = f.cell(row=r, column=7).value
    # 负值走红字
    if i == 5:
        f.cell(row=r, column=5).font = red
        f.cell(row=r, column=7).font = red
        f.cell(row=r, column=9).font = red

section(f, 12, "费率上限怎么读", 10)
notes = [
    "“费率上限”= 单笔增量毛利。意思是：把服务费抬到这个数，商家在这一单上正好不赚不亏。",
    "新客券上限 30 元/人，现在收 10 元，还有 20 元空间；满减券上限只有 5 元，现在收 4 元，几乎没有空间。",
    "满减券是这张表里最脆的：门槛 200、基线 150 时，只赚 5 元。要么把门槛提到 220 以上，要么把费率降到 5% 以下。",
    "平铺老客券没有上限——它的增量毛利是负的，任何费率都在亏。它只适合小比例做对照实验，不适合当主券。",
    "调价顺序建议：先把频次券、时段券、品类券做大（净/毛利 67%–88%），再回头优化满减券的门槛。",
]
r = 13
for t in notes:
    f.merge_cells(start_row=r, start_column=1, end_row=r, end_column=10)
    c = f.cell(row=r, column=1, value="· " + t)
    c.font = body
    c.alignment = left
    f.row_dimensions[r].height = 22
    r += 1

# ---------------------------------------------------------------- 4 商家账单
b = wb.create_sheet("4_商家账单")
b.sheet_view.showGridLines = False
b.column_dimensions["A"].width = 27
for col in "BCDEFG":
    b.column_dimensions[col].width = 15
b.column_dimensions["H"].width = 40

b.merge_cells("A1:F1")
b["A1"].value = "商家月度结算单（样例·第 3 个月）"
b["A1"].font = title_font
b["A1"].alignment = left

b.merge_cells("A2:F2")
b["A2"].value = "商家：XX 餐饮（示例）      门店：SH-000123      周期：第 3 个月      结算日：次月 10 日"
b["A2"].font = sub_font
b["A2"].alignment = left

section(b, 4, "一、经营数据", 6)
put(b, 5, 1, "项目", font=h2_font, fill=h2_fill, align=center)
put(b, 5, 2, "数值", font=h2_font, fill=h2_fill, align=center)
biz = [
    (6, "月订单数（单）", "='1_参数'!B9", NUM),
    (7, "月 GMV（元）", "='1_参数'!B10", MONEY),
    (8, "月新客数（人）", "='1_参数'!B7", NUM),
    (9, "券核销笔数（笔）", "='2_券种配比'!E25", NUM),
    (10, "券核销覆盖率", "=B9/B6", PCT),
]
for row, label, formula, fmt in biz:
    put(b, row, 1, label, align=left)
    put(b, row, 2, formula, fmt=fmt, align=right, fill=result_fill)

section(b, 12, "二、服务费明细", 6)
bheads = ["券种", "核销笔数", "券面抵扣", "合同费率", "单笔服务费", "服务费"]
for i, h in enumerate(bheads, start=1):
    put(b, 13, i, h, font=h2_font, fill=h2_fill, align=center)

for i, (name, base, rate, note) in enumerate(rate_meta):
    r = 14 + i
    qr = 19 + i  # 配比第 3 个月的数据行
    put(b, r, 1, name, align=left)
    put(b, r, 2, f"='2_券种配比'!E{qr}", fmt=NUM, align=right)
    put(b, r, 3, f"='2_券种配比'!G{qr}", fmt=MONEY, align=right)
    put(b, r, 4, rate, align=center)
    put(b, r, 5, f"=IF(B{r}=0,0,F{r}/B{r})", fmt=MONEY, align=right)
    put(b, r, 6, f"='2_券种配比'!N{qr}", fmt=MONEY, align=right)
    put(b, r, 8, note, font=body_s, align=left)

put(b, 20, 1, "服务费小计", font=bold, fill=total_fill, align=left)
put(b, 20, 2, "=SUM(B14:B19)", font=bold, fill=total_fill, fmt=NUM, align=right)
put(b, 20, 3, "=SUM(C14:C19)", font=bold, fill=total_fill, fmt=MONEY, align=right)
put(b, 20, 6, "=SUM(F14:F19)", font=bold, fill=total_fill, fmt=MONEY, align=right)

put(b, 21, 1, "商家月费", align=left)
put(b, 21, 6, "='1_参数'!B19", fmt=MONEY, align=right)

put(b, 22, 1, "本期应付合计", font=bold, fill=result_fill, align=left)
put(b, 22, 6, "=F20+F21", font=bold, fill=result_fill, fmt=MONEY, align=right)

section(b, 24, "三、商家收益测算", 6)
put(b, 25, 1, "增量毛利（已扣券面抵扣）", align=left)
put(b, 25, 6, "='2_券种配比'!J25", fmt=MONEY, align=right)
put(b, 26, 1, "减：平台服务费 + 月费", align=left)
put(b, 26, 6, "=F22", fmt=MONEY, align=right)
put(b, 27, 1, "商家净收益", font=bold, fill=result_fill, align=left)
put(b, 27, 6, "=F25-F26", font=bold, fill=result_fill, fmt=MONEY, align=right, )
put(b, 28, 1, "商家净收益 / GMV", align=left)
put(b, 28, 6, "=F27/B7", fmt=PCT, align=right)

section(b, 30, "四、与旧方案对比（同一家店、同一个 GMV）", 6)
cheads = ["项目", "旧方案", "新方案", "差额"]
for i, h in enumerate(cheads, start=1):
    put(b, 31, i, h, font=h2_font, fill=h2_fill, align=center)
comp = [
    (32, "券核销笔数", "='2_券种配比'!B41", "='2_券种配比'!C41", NUM),
    (33, "券面抵扣（让利）", "='2_券种配比'!B42", "='2_券种配比'!C42", MONEY),
    (34, "平台服务费", "='2_券种配比'!B43", "='2_券种配比'!C43", MONEY),
    (35, "增量毛利", "='2_券种配比'!B44", "='2_券种配比'!C44", MONEY),
    (36, "商家净收益", "='2_券种配比'!B45", "='2_券种配比'!C45", MONEY),
    (37, "平台收入", "='2_券种配比'!B46", "='2_券种配比'!C46", MONEY),
]
for row, label, old, new, fmt in comp:
    put(b, row, 1, label, align=left)
    put(b, row, 2, old, fmt=fmt, align=right)
    put(b, row, 3, new, fmt=fmt, align=right, fill=result_fill)
    put(b, row, 4, f"=C{row}-B{row}", fmt=fmt, align=right)

section(b, 39, "五、结算说明", 6)
notes = [
    "1. 计费以“核销”为准：顾客出示卡券、商家核销成功即计费；未核销不发券、不收费。",
    "2. 退款与冲减：全额退款整笔冲回；部分退款按比例冲减；跨月退款在次月账单抵扣。",
    "3. 争议处理：商家可在结算单出具后 7 个工作日内申诉，逾期视为确认。",
    "4. 刷单与低报：扣保证金、暂停结算、终止合同；新客结算延迟 30 天，便于去重核查。",
    "5. 开票：服务费开 6% 增值税专用发票，税目建议“信息技术服务”，以财务确认为准。",
]
r = 40
for t in notes:
    b.merge_cells(start_row=r, start_column=1, end_row=r, end_column=6)
    c = b.cell(row=r, column=1, value=t)
    c.font = body
    c.alignment = left
    r += 1

# ---------------------------------------------------------------- 5 平台测算
m = wb.create_sheet("5_平台测算")
m.sheet_view.showGridLines = False
m.column_dimensions["A"].width = 26
for col in "BCDE":
    m.column_dimensions[col].width = 16
m.column_dimensions["F"].width = 46

m.merge_cells("A1:F1")
m["A1"].value = "平台测算：单店模型、保本店数、规模情景"
m["A1"].font = title_font
m["A1"].alignment = left

section(m, 3, "一、单店经济模型（第 3 个月）", 6)
single = [
    (4, "单店月收入（含月费）", "='4_商家账单'!F22", MONEY),
    (5, "单店月服务成本", "='1_参数'!B18", MONEY),
    (6, "单店月毛利", "=B4-B5", MONEY),
    (7, "平台月固定成本", "='1_参数'!B17", MONEY),
    (8, "保本店数", "=B7/B6", '#,##0.0'),
]
for row, label, formula, fmt in single:
    put(m, row, 1, label, align=left)
    put(m, row, 2, formula, fmt=fmt, align=right, fill=result_fill)

section(m, 10, "二、规模情景", 6)
sheads = ["门店数", "月收入", "月成本", "月利润", "利润率", "备注"]
for i, h in enumerate(sheads, start=1):
    put(m, 11, i, h, font=h2_font, fill=h2_fill, align=center)
scen = [
    (12, 100, "单城起步"),
    (13, 300, "单城打透"),
    (14, 500, "单城 + 邻近一城"),
    (15, 1000, "区域复制"),
]
for row, n, note in scen:
    put(m, row, 1, n, fmt=NUM, align=right)
    put(m, row, 2, f"=A{row}*$B$4", fmt=MONEY, align=right)
    put(m, row, 3, f"=A{row}*$B$5+$B$7", fmt=MONEY, align=right)
    put(m, row, 4, f"=B{row}-C{row}", fmt=MONEY, align=right, fill=result_fill)
    put(m, row, 5, f"=D{row}/B{row}", fmt=PCT, align=right)
    put(m, row, 6, note, font=body_s, align=left)

section(m, 17, "三、旧方案 vs 新方案（单店）", 6)
put(m, 18, 1, "指标", font=h2_font, fill=h2_fill, align=center)
put(m, 18, 2, "旧方案", font=h2_font, fill=h2_fill, align=center)
put(m, 18, 3, "新方案", font=h2_font, fill=h2_fill, align=center)
put(m, 18, 4, "差额", font=h2_font, fill=h2_fill, align=center)
cmp2 = [
    (19, "平台单店月收入", "='2_券种配比'!B46", "='2_券种配比'!C46", MONEY),
    (20, "商家单店月净收益", "='2_券种配比'!B45", "='2_券种配比'!C45", MONEY),
    (21, "保本店数", "=$B$7/$B$19", "=$B$7/$C$19", '#,##0.0'),
]
for row, label, old, new, fmt in cmp2:
    put(m, row, 1, label, align=left)
    put(m, row, 2, old, fmt=fmt, align=right)
    put(m, row, 3, new, fmt=fmt, align=right, fill=result_fill)
    put(m, row, 4, f"=C{row}-B{row}", fmt=fmt, align=right)

section(m, 23, "四、关键结论", 6)
concl = [
    "1. 单店月收入 3,789 元（含月费），单店毛利 3,389 元，保本约 89 家店。",
    "2. 旧方案单店收入只有 2,400 元，且商家净收益是 −4,400 元；新方案商家 +6,661 元，平台 +3,789 元。",
    "3. 只换计费基数，平台单店月收入差 1,389 元；把通用券换成任务券组合，商家净收益从 −4,400 变成 +6,661，差 11,061 元。后者的优先级高一个数量级。",
    "4. 满减券是组合里最脆的一环（单笔只赚 5 元，费率 8% 已占 4 元），要么抬门槛，要么降费率。",
    "5. 平铺老客券保留 200 张做对照即可，不要放大——它是唯一确定亏钱的券种。",
    "6. 以上未计获客成本、BD 人力、坏账、补贴和税；真实盈亏要把这几项加进来再算一遍。",
]
r = 24
for t in concl:
    m.merge_cells(start_row=r, start_column=1, end_row=r, end_column=6)
    c = m.cell(row=r, column=1, value=t)
    c.font = body
    c.alignment = left
    m.row_dimensions[r].height = 20
    r += 1

# ---------------------------------------------------------------- 6 通用层
u = wb.create_sheet("6_通用层")
u.sheet_view.showGridLines = False
u.column_dimensions["A"].width = 24
for col in "BCDEF":
    u.column_dimensions[col].width = 19
u.column_dimensions["G"].width = 38

u.merge_cells("A1:G1")
u["A1"].value = "通用层：浅深度通用券的账（对照店券层）"
u["A1"].font = title_font
u["A1"].alignment = left

u.merge_cells("A2:G2")
u["A2"].value = ("通用券的成本由接券店承担，增量却归平台——所以深度只能浅。"
                 "这一页算清：能多浅、收多少、多少店保本、会员费能不能替代。")
u["A2"].font = sub_font
u["A2"].alignment = left

section(u, 4, "一、通用券的深度上限（百元单）", 7)
for i, h in enumerate(["深度档", "单笔抵扣", "平台费（20%）", "商家每单成本",
                       "商家成本 / GMV", "判断", "适用场景"], 1):
    put(u, 5, i, h, font=h2_font, fill=h2_fill, align=center)

depths = [
    (0.02, "能接受", "全品类会员价，最安全"),
    (0.03, "能接受", "大多数本地生活，推荐起点"),
    (0.05, "勉强", "高毛利 + 强流量才撑得住"),
    (0.10, "只有主渠道", "高毛利品类，且平台带来大部分客流"),
    (0.20, "不可能", "没有商家会为“不知道谁带来的”顾客付这个钱"),
]
for i, (d, verdict, scene) in enumerate(depths):
    r = 6 + i
    put(u, r, 1, d, fmt=PCT, align=right, font=bold, fill=input_fill)
    put(u, r, 2, f"=100*A{r}", fmt=MONEY, align=right)
    put(u, r, 3, f"=B{r}*'1_参数'!B31", fmt=MONEY, align=right)
    put(u, r, 4, f"=B{r}+C{r}", fmt=MONEY, align=right, fill=result_fill)
    put(u, r, 5, f"=D{r}/100", fmt=PCT, align=right)
    put(u, r, 6, verdict, align=center, font=(red if d >= 0.10 else body))
    put(u, r, 7, scene, font=body_s, align=left)

u.merge_cells("A11:G11")
u["A11"].value = ("注：10% 和 20% 两行的“保本店数”只是数学结果。现实中不会有商家接受 12%–24% 的接券成本，"
                  "所以那两行的平台收入是纸上收入，不能当成可行方案。")
u["A11"].font = sub_font
u["A11"].alignment = left

section(u, 13, "二、平台收入：三种计费口径与保本店数", 7)
for i, h in enumerate(["深度档", "口径A：折扣 × 20%", "口径B：GMV × 0.5%",
                       "口径C：GMV × 1%", "保本店数 (A)", "保本店数 (B)"], 1):
    put(u, 14, i, h, font=h2_font, fill=h2_fill, align=center)

for i in range(5):
    r = 15 + i
    put(u, r, 1, f"=A{6+i}", fmt=PCT, align=right, font=bold)
    put(u, r, 2, f"=0.2*A{r}*'1_参数'!$B$10", fmt=MONEY, align=right)
    put(u, r, 3, f"=0.005*'1_参数'!$B$10", fmt=MONEY, align=right)
    put(u, r, 4, f"=0.01*'1_参数'!$B$10", fmt=MONEY, align=right)
    put(u, r, 5, f"='1_参数'!$B$17/B{r}", fmt='#,##0', align=right)
    put(u, r, 6, f"='1_参数'!$B$17/C{r}", fmt='#,##0', align=right)

u.merge_cells("A20:G20")
u["A20"].value = "注：口径C（GMV × 1%）每店 1,000 元，保本 300 家，与深度无关，所以不单列。"
u["A20"].font = sub_font
u["A20"].alignment = left

section(u, 21, "三、会员费能不能替代通用层收入", 7)
put(u, 22, 1, "项目", font=h2_font, fill=h2_fill, align=center)
put(u, 22, 2, "数值", font=h2_font, fill=h2_fill, align=center)
u.merge_cells("C22:G22")
put(u, 22, 3, "说明", font=h2_font, fill=h2_fill, align=center)

fee_rows = [
    (23, "会员费（元/年）", 99, MONEY0, "蓝底可改"),
    (24, "折合月费（元/月）", "=B23/12", MONEY, "年费 ÷ 12"),
    (25, "通用层单店月收入（0.5%）", "=C15", MONEY, "取口径B、3% 档那行"),
    (26, "每店需要的付费会员数", "=B25/B24", '#,##0.0', "单店收入 ÷ 月费"),
    (27, "单城 300 店需要的会员数", "=B26*300", '#,##0', ""),
    (28, "若按 1% 收，每店会员数", "=D15/B24", '#,##0.0', "取口径C"),
    (29, "单城 300 店需要的会员数", "=B28*300", '#,##0', ""),
]
for row, label, val, fmt, note in fee_rows:
    put(u, row, 1, label, align=left)
    is_input = isinstance(val, (int, float))
    put(u, row, 2, val, fmt=fmt, align=right, font=bold,
        fill=(input_fill if is_input else None))
    u.merge_cells(start_row=row, start_column=3, end_row=row, end_column=7)
    put(u, row, 3, note, font=body_s, align=left)

section(u, 31, "四、两层对比：通用层是体验，店券层是生意", 7)
put(u, 32, 1, "维度", font=h2_font, fill=h2_fill, align=center)
put(u, 32, 2, "通用层（浅）", font=h2_font, fill=h2_fill, align=center)
u.merge_cells("C32:G32")
put(u, 32, 3, "店券层（深）", font=h2_font, fill=h2_fill, align=center)

comp_rows = [
    ("适用范围", "全平台通用", "单店专用"),
    ("深度", "2–5%（10% 极限）", "15–30%"),
    ("成本承担", "接券店", "发券店"),
    ("平台计费", "GMV 0.5–1%", "CPS / 增量 8–10%"),
    ("单店月收入", "500–1,000 元", "3,789 元（含月费）"),
    ("商家感知", "会员价，成本可预期", "净赚，但要先有增量"),
    ("单店保本店数", "300–600 家", "89 家"),
    ("用户体感", "到处能抵一点", "特定店抵很多"),
    ("平台角色", "留存与日常触达", "拉新与利润"),
    ("主要风险", "深度一高就没人接", "归因争议、刷单"),
]
for i, (dim, shallow, deep) in enumerate(comp_rows):
    r = 33 + i
    put(u, r, 1, dim, align=left)
    put(u, r, 2, shallow, align=left)
    u.merge_cells(start_row=r, start_column=3, end_row=r, end_column=7)
    put(u, r, 3, deep, align=left)

section(u, 44, "五、两层叠加后的单店模型", 7)
put(u, 45, 1, "项目", font=h2_font, fill=h2_fill, align=center)
put(u, 45, 2, "数值", font=h2_font, fill=h2_fill, align=center)
u.merge_cells("C45:G45")
put(u, 45, 3, "说明", font=h2_font, fill=h2_fill, align=center)

combo = [
    (46, "店券层单店月收入", "='4_商家账单'!F22", MONEY, "来自商家账单"),
    (47, "通用层单店月收入（0.5%）", "=C15", MONEY, "来自口径B"),
    (48, "合计单店月收入", "=B46+B47", MONEY, ""),
    (49, "单店月服务成本", "='1_参数'!B18", MONEY, ""),
    (50, "单店月毛利", "=B48-B49", MONEY, ""),
    (51, "保本店数", "='1_参数'!B17/B50", '#,##0.0', "对比只做店券层的 89 家"),
]
for row, label, val, fmt, note in combo:
    put(u, row, 1, label, align=left)
    put(u, row, 2, val, fmt=fmt, align=right, font=bold, fill=result_fill)
    u.merge_cells(start_row=row, start_column=3, end_row=row, end_column=7)
    put(u, row, 3, note, font=body_s, align=left)

section(u, 53, "六、结论", 7)
concl = [
    "1. 通用券最多 5%，10% 是极限，20% 不可能——不是平台不想做深，是接券店没有理由为“不知道谁带来的”顾客付 24 元/百元单。",
    "2. 通用层单独跑要 300–600 家店保本；店券层 89 家。所以通用层是体验，店券层是生意。",
    "3. 通用层收入可以被会员费替代，但每店约需 61 个付费会员（99 元/年）；单城 300 店就是 1.8 万会员。",
    "4. 两层叠加后单店月收入 4,289 元，保本 77 家，比只做店券层少 12 家。叠加有价值，但要先把店券层跑通。",
    "5. 顺序：先跑店券层（验证增量与归因），再叠通用层（做留存与日常触达）。反过来做，通用层会先烧掉商家的信任。",
]
r = 54
for t in concl:
    u.merge_cells(start_row=r, start_column=1, end_row=r, end_column=7)
    c = u.cell(row=r, column=1, value=t)
    c.font = body
    c.alignment = left
    u.row_dimensions[r].height = 22
    r += 1

# 打印设置
for sh in wb.worksheets:
    sh.page_setup.orientation = "landscape"
    sh.page_setup.fitToWidth = 1
    sh.sheet_properties.pageSetUpPr.fitToPage = True

wb.save(OUT)
print("saved:", OUT)
print("sheets:", wb.sheetnames)




