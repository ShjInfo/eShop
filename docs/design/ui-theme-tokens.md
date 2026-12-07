# 界面主题改造清单（Phase 0）

2026-12-04。承接 [界面风格审视与可换主题建议](ui-style-and-themes.md)。**本轮只出清单，不改代码。**

## 0. 已确认

| 事项 | 决定 |
| --- | --- |
| 默认主题 | **晨光**（新安装、未设置过的账号与终端） |
| 夜航 | **进 POS**；POS 默认跟随系统，夜班可固定夜航 |
| 素纸 | **先给经营**（经营后台与 POS，含平台财务），顾客端暂不提供 |

据此，可选项按角色收敛：

| 角色 | 可选外观 |
| --- | --- |
| 顾客端（App／Web） | 跟随系统、晨光、夜航 |
| 经营端（App／Web／POS） | 跟随系统、晨光、夜航、素纸 |
| 平台维护／平台财务 | 跟随系统、晨光、夜航、素纸 |

## 1. 量级：这是一次"清淤"，不是换色

对 `src/ClientApp`（xaml／cs）与 `src/WebApp`（css／razor）逐文件扫描，去掉 obj：

- **793 个不同色值、1,515 处引用**（客户端 385 个，Web 408 个）。
- 覆盖极长尾：前 10 个色值只占 12% 引用，前 50 个占 29%，前 100 个占 41%；**531 个色值只出现 1 次**。
- 家族分布：

| 家族 | 色值数 | 引用数 | 处理 |
| --- | --- | --- | --- |
| green | 444 | 827 | 并入 primary／success／tint |
| neutral | 192 | 396 | 并入 ink／muted／line／surface（分暖灰与冷灰） |
| teal | 23 | 81 | 全部退休，并入 primary |
| red | 53 | 79 | 并入 danger／accent |
| amber | 52 | 77 | 并入 warning |
| blue | 22 | 43 | 并入 info／focus-ring |
| lime | 5 | 10 | 逐项复核 |
| purple | 2 | 2 | 逐项复核 |

结论：**逐色替换不可行**，531 个一次性色值应当删除而不是映射。做法是"Token 表 + 归并规则 + 分面清单"，热点手工、长尾按规则。

## 2. Token 总表

### 2.1 颜色（28 个）

> 本表为 2026-12-04 初稿。**定稿以 [Token 定稿评审表](ui-theme-token-final-review.md) 为准**：键数为 29（+2 个交互叠加键），夜航 muted-2 已由 WK-20261207-24 改为 `#94A09A`，line-strong 不承担非文本 3:1。下表数值供追溯，不作为现状依据。

对比度一列为该 Token 作为文字色时的最低值（对应其常用底色）。

| Token | 用途 | 晨光 | 夜航 | 素纸 | 对比度 |
| --- | --- | --- | --- | --- | --- |
| canvas | 页面底 | `#F7F3EA` | `#121614` | `#FFFDF8` | — |
| surface | 卡片、弹层 | `#FFFFFF` | `#1A211D` | `#FFFFFF` | — |
| surface-2 | 内嵌、表头、悬停 | `#F1ECE1` | `#222B25` | `#F5F2EA` | — |
| surface-3 | 选中行、当前分区 | `#EDF4EF` | `#233A2C` | `#EDE9DE` | — |
| scrim | 弹窗遮罩 | `rgba(20,26,22,.48)` | `rgba(0,0,0,.62)` | `rgba(17,17,17,.50)` | — |
| ink | 正文 | `#1C2A22` | `#E9EFE9` | `#111111` | 13.5:1 |
| ink-2 | 次标题、强调正文 | `#33443A` | `#CBD5CE` | `#2E2E2E` | 9.3:1 |
| muted | 辅助说明 | `#4F5F54` | `#A7B5AA` | `#4A4A4A` | 6.1:1 |
| muted-2 | 弱化、占位、时间戳 | `#5B6B60` | `#8A988F` | `#5E5E5E` | 5.1:1 |
| line | 分隔线 | `#E3DCCE` | `#313C34` | `#111111` | — |
| line-strong | 输入框边框 | `#CFC6B4` | `#46544A` | `#111111` | — |
| primary | 主操作、当前态 | `#14532D` | `#7CC79E` | `#0B3D24` | 8.2:1 |
| primary-hover | 主操作悬停 | `#0F3D22` | `#93D5B0` | `#082E1B` | — |
| primary-tint | 主色浅底 | `#E6F0E8` | `#1B2F22` | `#FFFFFF` | — |
| on-primary | 主按钮文字 | `#FFFFFF` | `#0C2417` | `#FFFFFF` | 8.2:1 |
| accent | 价格、待办、需注意 | `#B4452F` | `#E29479` | `#9C2E1F` | 4.95:1 |
| accent-tint | 朱砂浅底 | `#F7E7E1` | `#3A241D` | `#FFFFFF` | — |
| on-accent | 朱砂底上的文字 | `#FFFFFF` | `#2A130C` | `#FFFFFF` | 5.5:1 |
| success | 已完成、已入账 | `#256B45` | `#7CC79E` | `#1F5A38` | 6.4:1 |
| success-tint | 成功浅底 | `#E4F0E8` | `#17301F` | `#FFFFFF` | — |
| warning | 待处理、待核对 | `#8A5A00` | `#E8C17A` | `#6B4700` | 5.2:1 |
| warning-tint | 警告浅底 | `#FBEFD8` | `#3A2E14` | `#FFFFFF` | — |
| danger | 删除、失败、冲红 | `#B3261E` | `#F2A7A0` | `#8C1D18` | 6.5:1 |
| danger-tint | 危险浅底 | `#FDEBEA` | `#3B1E1C` | `#FFFFFF` | — |
| info | 提示、外部链接 | `#2B5B7A` | `#8FB8D6` | `#244A63` | 7.3:1 |
| info-tint | 信息浅底 | `#E8F0F6` | `#1B2C38` | `#FFFFFF` | — |
| focus | 键盘焦点环 | `#2B5B7A` | `#8FB8D6` | `#111111` | ≥3:1（非文本） |
| zebra | 表格斑马纹 | `rgba(28,42,34,.02)` | `rgba(233,239,233,.03)` | `#F7F4EC` | — |

### 2.2 形状、密度、字体、动效

| Token | 晨光 | 夜航 | 素纸 | 说明 |
| --- | --- | --- | --- | --- |
| radius-sm | 6 | 6 | 2 | 输入框、标签 |
| radius-md | 12 | 12 | 4 | 卡片、弹窗 |
| border-width | 1 | 1 | 1.5 | 素纸靠线不靠影 |
| shadow-sm/md | 有（3%/6%） | 无，用边框 | 无 | 夜航抬升靠表面亮度 |
| space-1…6 | 4/8/12/16/24/32 | 同 | 同 | 与现有 Web 间距对齐 |
| row-height | 40（舒适）/36（紧凑） | 同 | 同 | POS 默认紧凑 |
| text-page | 16/400 | 16/400 | 16/400 | 页面标题，沿用业务规范 |
| text-section | 14/600 | 14/600 | 14/600 | 分区标题 |
| text-body | 14/400 | 14/400 | 14/400 | 正文 |
| text-table | 13/400；表头 13/600 | 同 | 同 | 紧凑表格 |
| text-aux | 12/400 | 12/400 | 12/400 | 辅助说明 |
| text-footnote | 11/400 | 11/400 | 11/400 | 仅费用脚注，不承载关键信息 |
| text-money | 14/600，`tabular-nums` | 同 | 同 | 金额一律等宽数字 |
| motion | 140ms／220ms | 同 | 同 | `prefers-reduced-motion` 时归零 |

### 2.3 与现有资源的对应

`Colors.xaml` 已有键（42 处引用）按下表迁移，旧键保留一个版本做别名，第三阶段删除：

| 现有键 | 新 Token |
| --- | --- |
| `AccentColor` `#00857D`、`GreenColor` `#00A69C`、`LightGreenColor` `#83D01B` | 退休，统一 `primary` |
| `TextColor` `#000` | `ink` |
| `TextLightColor` `#444` | `ink-2` |
| `LightTextColor` `#979797`、`TextTertiaryColor` `#9CA3AF` | `muted-2`（同时提高对比度） |
| `TextSecondaryColor` `#6B7280` | `muted` |
| `ErrorColor` `#ff5252` | `danger` |
| `WarningColor` `#B45309` | `warning` |
| `SeparatorLineColor` `#CCCCCC`、`DisabledSurfaceColor` `#D1D5DB` | `line-strong` |
| `SurfaceMutedColor` `#F7F8FA` | `surface-2` |
| `OnAccentSoftColor` `#D9F3E3` | `primary-tint` |
| `DarkSurfaceColor` `#2C2C2C` | `surface-2`（夜航） |
| `ScrimColor` `#66000000` | `scrim` |
| `HoverOverlayColor`／`PressedOverlayColor` | `state-hover`／`state-pressed`（主色 6%／10%） |

Web 端 `app.css` 的 Layer 1／Layer 2 已是正确结构，只需扩成三组 `[data-theme]` 变量，并让 `workspace*.css`、`operations*.css` 等引用变量。

## 3. 归并规则

自动分类只能做初筛，语义仍按页面判断。规则如下：

| 家族 | 判定 | 目标 | 备注 |
| --- | --- | --- | --- |
| teal（hue 175–200） | 全部 | `primary` | 81 处旧青绿，退休；含店铺 `ThemeColor` 默认值 |
| green | L<24 | `primary`／`primary-hover` | 深绿文字与主按钮 |
| green | 24≤L<36 | `primary-soft`／`success` | 次级绿、成功文字 |
| green | 36≤L<62 | `success`／`muted` | 逐项看语义 |
| green | 62≤L<86 | `line-soft` | 绿灰边框 |
| green | L≥86 | `primary-tint`／`success-tint` | 浅绿底 |
| neutral 暖灰 | 按亮度 | `ink`→`muted-2`→`line-strong`→`surface` | 现有主色系 |
| neutral 冷灰（slate） | 按亮度 | 同上 | `#334155`×8、`#64748B`×8、`#E2E8F0`×8、`#1E293B`×7、`#475569`×7；**冷灰统一转暖灰**，这是观感统一的关键一步 |
| red | L<45 | `danger` | 错误、失败 |
| red | 45≤L<75 | `accent` | 价格、待办；价格 `#E1251B` 归此类，不算错误 |
| red | L≥75 | `danger-tint` | 浅红底 |
| amber | L<55 | `warning` | 待核对 |
| amber | L≥55 | `warning-tint` | 浅琥珀底 |
| blue | 饱和度高、L<55 | `info`／`focus` | `#1672DF`（15 处）是焦点环，不是装饰色 |
| blue | 低饱和 | 归 neutral | 与 slate 合并 |
| lime／purple | — | 人工复核 | 共 7 个色值、12 处 |

判定口径：`hue`、`lightness`、`saturation` 由 HSL 计算，明细见 CSV。

## 4. 热点 30

前 30 个色值合计 346 处（22.8%），需要手工确认语义后替换；其余按第 3 节规则批量处理。

| # | 范围 | 现有色值 | 引用 | 家族 | 目标 Token | 动作 |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | client | `#155E63` | 37 | teal | primary（旧青绿，退休） | retire |
| 2 | web | `#14532D` | 21 | green | primary / primary-hover | map |
| 3 | web | `#FFFFFF` | 19 | neutral | surface | map |
| 4 | client | `#34513E` | 17 | green | primary-soft / success | map |
| 5 | client | `#176C59` | 16 | green | primary-soft / success | map |
| 6 | web | `#1672DF` | 15 | blue | info / focus-ring | review |
| 7 | client | `#FFFFFF` | 15 | neutral | surface | map |
| 8 | client | `#245B50` | 13 | green | primary-soft / success | map |
| 9 | client | `#176C5F` | 12 | green | primary-soft / success | map |
| 10 | web | `#243A2E` | 12 | green | primary / primary-hover | map |
| 11 | client | `#6B7280` | 12 | neutral | muted | map |
| 12 | client | `#EDF4F1` | 12 | green | primary-tint / success-tint | map |
| 13 | web | `#155E63` | 11 | teal | primary（旧青绿，退休） | retire |
| 14 | client | `#CBD5E1` | 11 | neutral | line-strong·冷 | map |
| 15 | client | `#26332B` | 10 | green | primary / primary-hover | map |
| 16 | client | `#26834A` | 9 | green | primary-soft / success | map |
| 17 | web | `#DCE6DF` | 9 | green | primary-tint / success-tint | map |
| 18 | web | `#DFE7E3` | 9 | green | primary-tint / success-tint | map |
| 19 | web | `#EDF3EF` | 9 | green | primary-tint / success-tint | map |
| 20 | client | `#334155` | 8 | neutral | ink-2·冷 | map |
| 21 | client | `#64748B` | 8 | neutral | muted·冷 | map |
| 22 | web | `#B9CDC0` | 8 | green | line-soft | review |
| 23 | client | `#E2E8F0` | 8 | neutral | line·冷 | map |
| 24 | client | `#1E293B` | 7 | neutral | ink·冷 | map |
| 25 | client | `#475569` | 7 | neutral | ink-2·冷 | map |
| 26 | client | `#CCCCCC` | 7 | neutral | line-strong | map |
| 27 | client | `#00857D` | 6 | teal | primary（旧青绿，退休） | retire |
| 28 | client | `#0E6B5C` | 6 | green | primary / primary-hover | map |
| 29 | client | `#14532D` | 6 | green | primary / primary-hover | map |
| 30 | web | `#34513E` | 6 | green | primary-soft / success | map |

## 5. 分面改造清单

引用数为该面扫描到的颜色引用，用来估工，不含结构改动。

### 5.1 客户端·经营与 POS（284 处）

- [ ] `Colors.xaml`：按 2.3 建新键；旧键保留别名。
- [ ] `Styles.xaml`：Button／Entry／Frame 默认态改用 Token，去掉写死的 6px 圆角。
- [ ] `ShopPosView*.cs`、`PosFocusController`、`ShopPosView.Layout/Pickup`：面板色改 `surface`／`surface-2`；同组描边按钮并为分段控件；默认紧凑密度。
- [ ] `ShopChatWorkspace.Directory`、`ProfileNavigationHost`：侧栏与选中态改 `surface-3`／`primary`。
- [ ] 收银成功、挂单、退款状态：分别 `success`／`warning`／`danger`，且每处都带文字，不只靠颜色。
- [ ] `PosReceiptPreviewView`、`InventoryPrintPanel`：冻结白底黑字，不接主题。

### 5.2 客户端·顾客浏览（237 处）

- [ ] `CatalogView`、`CatalogItemView`、`Templates/ProductTemplate`：价格 `#E1251B` → `accent`；评分星单独 `rating` 值。
- [ ] `MapView`、`MapDiscoveryControls`：只换顶栏、筛选、卡片 chrome；瓦片与高德标记不动；节日配色保持数据驱动。
- [ ] `Profile*`、`ConsumptionCalendar`：卡片与选中态改 Token。
- [ ] 底栏图标改为线性／选中填充两态。

### 5.3 客户端·弹窗与共享组件（50 处）

- [ ] `VoucherModal`、`VoucherCorrectionAiDialog`、`AiQuestionComposer`、`AiGuidancePresentation`：`surface` + `scrim`，AI 结论条用 `info-tint`。
- [ ] `HelpSheet`、`HelpErrorCard`、`ContactDirectoryPage`、`PageChromeButton`：去掉逐页写死的绿。
- [ ] `TaskCouponManagementPage`：优惠券状态色统一。

### 5.4 客户端·平台维护（38 处）

- [ ] `AdminNavigationHost.xaml`：平台侧栏与选中态。
- [ ] `PlatformFeeReportView`、`PlatformFestivalView`：表格与高亮行改 `surface-3`／`primary-tint`。
- [ ] 平台顶栏与店铺顶栏共用同一套 Token，仅内容不同。

### 5.5 Web·经营（326 处）

- [ ] `app.css`：增加 `[data-theme="dawn|night|paper"]` 三组变量；`color-scheme` 同步。
- [ ] `workspace.css`（86 处）：页面底、卡片、状态条、消息面板改 `var()`。
- [ ] `operations.css`、`operations-navigation.css`（57 处）：侧栏、表格、筛选、焦点环。
- [ ] `pos-workspace.css`（57 处）：`--pos-green` 停用，改由全局 Token 派生；夜航下 POS 单独复核。
- [ ] `voucher-entry.css`（71 处）：凭证表格、借贷方、差额提示改 `success`／`danger`／`warning`。
- [ ] `platform-finance.css`（15 处）：金额 `tabular-nums`、合计行双线。
- [ ] `shop-design.css`、`weather-settings.css`：弹窗与表单控件。

### 5.6 Web·顾客（337 处）

- [ ] `store.css`、`product-detail.css`、`card-templates.css`、`street-map*.css`、`mall-navigation.css`、`service-cards.css`、`about.css`、`shop-chat.css`、`letter-compose.css`、`contact-manager.css`：裸色改 `var()`。
- [ ] 顾客端只提供晨光／夜航；**不提供素纸**。
- [ ] 店铺 `ThemeColor` 仍只作用于店铺页头部与主按钮，不进入全局 chrome；新店默认值由 `#155E63` 改为 `#14532D`，老店数据不迁移。

### 5.7 Web·平台财务（15 处）

- [ ] 四张报表、明细账、凭证：数字等宽右对齐；负数朱砂带符号；合计行上下双线。
- [ ] 打印与导出走固定黑白，不接主题。

### 5.8 打印与小票（20 处，冻结）

- [ ] `inventory-print.css`、`PosReceiptPreviewView`、标签打印：保持黑字白底，加注释标记"print frozen"，验收时做像素对比。

## 6. 例外：明确不接主题

| 对象 | 原因 |
| --- | --- |
| 小票、标签、打印预览 | 热敏纸只有黑白，主题化会印不清 |
| 地图瓦片、高德标记 | 第三方渲染，只换周边 chrome |
| 节日主题（festive-red／warm-gold／winter-blue） | 运营数据，按节日切换 |
| 店铺 `ThemeColor` | 店铺自有品牌，作用域限定店铺页 |
| 微信等第三方品牌色 | 品牌规范 |
| 业务状态语义 | 红=错误／冲红，朱砂=价格与待办，不可互换 |

## 7. 验收清单

- [ ] 非打印引用 ≥95% 走 Token（1,515 − 20 打印 = 1,495，目标裸色 ≤75 处）。
- [ ] 裸 hex 只允许出现在 `tokens.css`、`Colors.xaml`、打印样式、节日／店铺数据文件；加 lint 规则。
- [ ] 对比度脚本：文字 ≥4.5:1；≥18px 或粗体 ≥3:1；焦点环 ≥3:1。
- [ ] 三套主题 × 三端逐页截图；夜航下 POS 连续 30 分钟可读性走查。
- [ ] 200% 字号、系统 125%／150% 缩放下不截断、不重叠。
- [ ] 打印、导出、地图瓦片与改造前逐像素一致。
- [ ] 切换外观 <100ms、无首屏闪白；顾客跟账号、经营跟终端。
- [ ] 店铺自定义 `ThemeColor` 仍生效，且不污染全局。
- [ ] 操作手册截图重拍，V1.32 记录新外观与切换步骤。

## 8. 排期（建议）

| 阶段 | 内容 | 人日 |
| --- | --- | --- |
| 0 | 本清单、Token 定稿、CSV 复核 | 2 |
| 1 | Token 层 + 晨光；修 2.3 的对比度硬伤 | 5 |
| 2 | 夜航 + 外观设置 + POS 夜班 | 8 |
| 3 | 素纸（经营）+ 密度 + 图标统一 | 5 |
| 4 | 旧键删除、lint、手册重拍 | 2 |

## 9. 风险

| 风险 | 应对 |
| --- | --- |
| 冷灰转暖灰后，生成页面观感变化大 | 先做 3 个样板页（工作台、凭证、POS）评审，再全量 |
| 旧青绿退休影响店铺默认主题 | 只改新店默认值，老店数据不动 |
| 截图基线大面积失效 | 改造前先冻结基线，逐面更新 |
| POS 主题与硬件亮度叠加 | 夜航在真机、真实灯光下验收，不只看显示器 |
| 主题切换与权限／状态混淆 | 主题只换视觉，不改文案与状态色语义 |

## 10. 附件

- [色值清单 CSV](ui-theme-color-inventory.csv)：793 行，UTF-8（带 BOM，可直接用 Excel 打开）。列含义：`scope` 端别、`hex` 色值、`refs` 引用数、`family` 家族、`hue/light/sat` HSL、`suggested_token` 建议 Token、`action`（map／review／retire／keep）、`note` 冷暖标记、`files` 前 4 个使用文件。
- `review` 共 126 行，需人工定语义；`retire` 23 行（旧青绿）；`keep` 16 行（打印）。

---

依据：`color.md`、`dark-mode.md`、`typography.md`、`layout.md`、`accessibility.md`、`branding.md`（Apple HIG，经 apple-design 技能读取）；对比度按 WCAG 2.x 相对亮度公式计算。
