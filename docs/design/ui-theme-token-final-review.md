# 界面主题 Token 定稿评审表（阶段 0）

2026-12-07，WK-20261207-22。承接 [主题改造清单](ui-theme-tokens.md)（WK-20261204-38）与 [复审建议](ui-style-feasibility-review.md)（WK-20261207-19）。用户已确认启动阶段 0。

**已定稿（2026-12-07 用户确认）**：① 29 键三套色值按本表定稿（含 ⑤ 新增的 danger-hover）；② 顾客商城交互色维持单色墨，朱砂只进经营/财务与价格场景；③ 分隔线降深为 line，样板页实证；④ 样板页端别＝工作台/凭证走 WebApp、POS 走 MAUI Windows；⑤ danger-hover 新增语义键（28→29 键）按建议采纳。另有 state-hover／state-pressed 两个交互叠加键（primary 6%／10%），随 LAYER 2b 实装，不计入 29 键。进入三样板页实施。

**2026-12-07 复核修订（WK-20261207-24）**：独立脚本重算并逐项复查后修订五处——（一）补 danger-hover 三套色值；（二）夜航 muted-2 `#8A988F`→`#94A09A`（原值在 surface-3 上仅 4.07，不达 4.5）；（三）对比度列改标「常用底色」并补最坏底色复核（1.1）；（四）line-strong 不再承担非文本 3:1，改由 focus 承担键盘可见性（1.1）；（五）数字勘误：38 号清单实列 18 键（非 16）、凭证热点 54 行（非 52）、旧键分表 36／5／9（非 30／5／15）。修订依据见 1.1、3.1、5.1。

对比度按 WCAG 2.x 相对亮度公式复算（共 41 组色对：37 组新 Token＋4 组旧键硬伤，22 号脚本 `tmp/wk22-contrast.py`、24 号复核脚本 `tmp/wk24-values.py`，均为会话临时产物不入库）。与 38 号清单旧表数值有出入的，以本轮复算为准并在下文标注。

## 一、颜色 Token 定稿表（29 个）

「对比度（常用底色）」为该 Token 作文字色时在其常用底色上的复算值（多数为 `surface`，晨光 ink 用 `canvas`，晨光 warning 用 `warning-tint`）；阈值：正文 ≥4.5:1。最坏底色复核见 1.1。

| Token | 用途 | 晨光 | 夜航 | 素纸 | 对比度（常用底色） |
| --- | --- | --- | --- | --- | --- |
| canvas | 页面底 | `#F7F3EA` | `#121614` | `#FFFDF8` | — |
| surface | 卡片、弹层 | `#FFFFFF` | `#1A211D` | `#FFFFFF` | — |
| surface-2 | 内嵌、表头、悬停 | `#F1ECE1` | `#222B25` | `#F5F2EA` | — |
| surface-3 | 选中行、当前分区 | `#EDF4EF` | `#233A2C` | `#EDE9DE` | — |
| scrim | 弹窗遮罩 | `rgba(20,26,22,.48)` | `rgba(0,0,0,.62)` | `rgba(17,17,17,.50)` | — |
| ink | 正文 | `#1C2A22` | `#E9EFE9` | `#111111` | 晨光 13.51（canvas）／夜航 14.06（surface）／素纸 18.88 |
| ink-2 | 次标题、强调正文 | `#33443A` | `#CBD5CE` | `#2E2E2E` | 10.35／10.90／13.58 |
| muted | 辅助说明 | `#4F5F54` | `#A7B5AA` | `#4A4A4A` | 6.78／7.69／8.86 |
| muted-2 | 弱化、占位、时间戳 | `#5B6B60` | `#94A09A` | `#5E5E5E` | 5.65、4.80（surface-2）／6.06、5.38、4.53（surface-3）／6.48 |
| line | 分隔线 | `#E3DCCE` | `#313C34` | `#111111` | —（非文本） |
| line-strong | 输入框边框 | `#CFC6B4` | `#46544A` | `#111111` | —（非文本；实测 1.53／2.28／18.58，见 1.1） |
| primary | 主操作、当前态 | `#14532D` | `#7CC79E` | `#0B3D24` | 9.11／8.22／12.30 |
| primary-hover | 主操作悬停 | `#0F3D22` | `#93D5B0` | `#082E1B` | — |
| primary-tint | 主色浅底 | `#E6F0E8` | `#1B2F22` | `#FFFFFF` | — |
| on-primary | 主按钮文字 | `#FFFFFF` | `#0C2417` | `#FFFFFF` | 9.11／8.22／12.30 |
| accent | 价格、待办、需注意 | `#B4452F` | `#E29479` | `#9C2E1F` | 5.48／6.84／7.44 |
| accent-tint | 朱砂浅底 | `#F7E7E1` | `#3A241D` | `#FFFFFF` | — |
| on-accent | 朱砂底上的文字 | `#FFFFFF` | `#2A130C` | `#FFFFFF` | 5.48／7.31／7.44 |
| success | 已完成、已入账 | `#256B45` | `#7CC79E` | `#1F5A38` | 6.43／8.22／8.15 |
| success-tint | 成功浅底 | `#E4F0E8` | `#17301F` | `#FFFFFF` | — |
| warning | 待处理、待核对 | `#8A5A00` | `#E8C17A` | `#6B4700` | 5.20／7.81／8.31（warning-tint） |
| warning-tint | 警告浅底 | `#FBEFD8` | `#3A2E14` | `#FFFFFF` | — |
| danger | 删除、失败、冲红 | `#B3261E` | `#F2A7A0` | `#8C1D18` | 6.54／8.45／9.11 |
| danger-tint | 危险浅底 | `#FDEBEA` | `#3B1E1C` | `#FFFFFF` | — |
| danger-hover | 危险悬停（24 号补值） | `#8C1D18` | `#F6BDB7` | `#6E1712` | 9.11／10.07／11.70 |
| info | 提示、外部链接 | `#2B5B7A` | `#8FB8D6` | `#244A63` | 7.29／7.81／9.40 |
| info-tint | 信息浅底 | `#E8F0F6` | `#1B2C38` | `#FFFFFF` | — |
| focus | 键盘焦点环 | `#2B5B7A` | `#8FB8D6` | `#111111` | 非文本 ≥3:1（实测 6.58–7.29／7.81–8.69／18.58–18.88） |
| zebra | 表格斑马纹 | `rgba(28,42,34,.02)` | `rgba(233,239,233,.03)` | `#F7F4EC` | — |

**结论：上表 37 组文字色对按各自常用底色全部 ≥4.5:1，0 项不达标；按 canvas／surface-2／surface-3 取最坏底色复核 30 组（10 个文字键×3 套），改值后最低为夜航 muted-2 4.53、晨光 accent 4.65、晨光 muted-2 4.80，仍全部达标（见 1.1）。** 非文本键：focus 三套 6.58–18.88 达标；line-strong 不再作为 3:1 承担者（见 1.1）。 与 38 号旧表的差异（旧表按不同底色组合计算）：晨光 muted 6.1→6.78、muted-2 5.1→5.65、primary 8.2→9.11、accent 4.95→5.48、danger 6.5→6.54、info 7.3→7.29（此项为微降 0.01，仍远高于阈值）；素纸 ink 18.6→18.88、primary 12.1→12.30。除 info 外均向好或持平，无新增风险。

**既有硬伤复算确认（阶段 1 必修）**：`TextTertiaryColor #9CA3AF` 白底 **2.54:1**、`PlaceholderTextColor #B0B0B0` 白底 **2.17:1**、`TextSecondaryColor #6B7280` 网页浅灰面 `#F6F6F4` **4.47:1**（白底 4.83 达标；客户端 `SurfaceMutedColor #F7F8FA` 上为 4.55，刚好达标，两处端别不同需分开看待）。三处分别由 muted-2、muted-2、muted 接管后全部达标。

### 1.1 取底口径、最坏底色与 line-strong（WK-20261207-24 补）

- **取底**：定稿值按各 Token 的常用底色复算（多数 `surface`；晨光 `ink` 用 `canvas`；晨光 `warning` 用 `warning-tint`）。因取底不同会使数字不可比，另按 `canvas`／`surface-2`／`surface-3` 三者取最小复核，覆盖内嵌区块与选中行。
- **最坏底色结果**（阈值 4.5）：晨光最低 muted-2 4.80、accent 4.65；夜航最低 muted-2 4.53、accent 5.11；素纸最低 muted-2 5.35。warning 在其浅底 `warning-tint` 上为 5.20／7.81／8.31。其余文字键三套均 ≥5.0。
- **夜航 muted-2 已改值**：`#8A988F`→`#94A09A`。原值对 `surface-3`（选中行、当前分区）仅 4.07，是唯一低于 4.5 的常用组合；新值 6.06／5.38／4.53（surface／surface-2／surface-3）。
- **line-strong 不承担 3:1**：实测对 canvas 为晨光 1.53、夜航 2.28、素纸 18.58；对 surface 为 1.69／2.05／18.88，均不足 3:1。口径定为：line／line-strong 属装饰性分隔与非必要边界，输入框由标签、surface 与 canvas 的底色差识别；键盘可见性由 focus 承担（6.58–7.29／7.81–8.69／18.58–18.88）。若后续出现「无标签、仅靠边框识别」的控件，须新增 ≥3:1 的专用键，不得复用 line-strong。
- **danger-hover**：24 号补值 9.11／10.07／11.70（对 surface），均 ≥4.5；素纸值随阶段 3 落字典。

## 二、非颜色 Token（沿用 38 号，不改）

| Token | 晨光 | 夜航 | 素纸 |
| --- | --- | --- | --- |
| radius-sm / radius-md | 6 / 12 | 6 / 12 | 2 / 4 |
| border-width | 1 | 1 | 1.5 |
| shadow | 轻阴影 | 无（表面亮度分层） | 无（描边） |
| row-height | 40 舒适 / 36 紧凑 | 同 | 同（POS 默认紧凑） |
| 字号 | 16/14/14/13/12/11，沿用业务规范，主题不改字号 | 同 | 同 |
| motion | 140/220ms，`prefers-reduced-motion` 归零 | 同 | 同 |

补充口径（WK-20261207-25）：

- **圆角**：网页 LAYER 2 现为 `--radius-sm 8px`／`--radius-md 12px`，与本表 6／12 不一致。样板页未改圆角；阶段 1 统一为 6／12 前需单独评审，因为会同时影响全站按钮、输入框与卡片。
- **素纸的 tint**：6 个 `*-tint` 键在素纸下均等于 `surface`，凡**仅靠 tint 填充**表达选中或状态（选项卡选中、状态胶囊、待办块）的组件在素纸下没有视觉差异。阶段 3 必须改为描边（line／line-strong）或文字加深，不得依赖填充；`.workspace-todo` 已同时用竖线，POS 选项卡选中态属待改项。

## 三、旧键迁移表（Colors.xaml 实核 50 键）

本轮逐键核对 `Resources/Styles/Colors.xaml`（50 个 x:Key，含 1 个 CurrencySymbol 字符串）。分表实为语义迁移 36 键（3.1）、青绿退休 5 键（3.2）、保留不动 9 键（3.3），合计 50、无重无漏。38 号清单 2.3 实列 **18 键**（此前误记为 16），其余 32 键处置如下：

### 3.1 语义键 → 新 Token（阶段 1 改引用；旧键保留一个版本作别名，随 38 号排期在收尾阶段删除）

| 旧键 | 现值 | 新 Token | 备注 |
| --- | --- | --- | --- |
| TextColor | `#000` | ink | |
| TextLightColor | `#444` | ink-2 | |
| LightTextColor / TextTertiaryColor | `#979797` / `#9CA3AF` | muted-2 | 对比度硬伤修复 |
| PlaceholderTextColor | `#B0B0B0` | muted-2 | 对比度硬伤修复 |
| TextSecondaryColor | `#6B7280` | muted | |
| ErrorColor / ValidationErrorTextColor | `#ff5252` / `#B3261E` | danger | 两键合一 |
| DarkValidationErrorTextColor | `#FFB4AB` | danger（夜航值） | 并入夜航字典 |
| WarningColor | `#B45309` | warning | |
| SeparatorLineColor / GrayColor | `#CCCCCC` / `#e2e2e2` | line-strong / line | |
| DisabledSurfaceColor / DefaultButtonClassBackgroundColor | `#D1D5DB` / `#C9C9C9` | line-strong | 禁用态表面 |
| DisabledColor | `Gray` | muted-2 | 命名色改 Token |
| SurfaceMutedColor / LightGrayColor | `#F7F8FA` / `#eeeeee` | surface-2 | 冷灰转暖 |
| OnAccentSoftColor | `#D9F3E3` | primary-tint | |
| DarkSurfaceColor | `#2C2C2C` | surface-2（夜航） | |
| ScrimColor | `#66000000` | scrim | |
| HoverOverlayColor / PressedOverlayColor / OnAccentOverlayColor | 青绿半透明（OnAccentOverlayColor 为白色半透明） | state-hover / state-pressed（primary 6%/10%） | 旧青绿退休 |
| HighlightColor | `#ed361a` | accent | 价格/高亮红，非错误 |
| ImportantColor | `#2556cb` | info | |
| iOSDefaultTintColor | `#007aff` | info | 平台蓝并入 |
| LightBackgroundColor / ShellBackgroundColor / CatalogBackgroundColor | `#FFFFFF` | canvas / surface | CatalogBackgroundColor 保留运行时替换机制（店铺外观） |
| LightForegroundColor / LightFontColor | `#222222` | ink | |
| DarkBackgroundColor / DarkFontColor / DarkForegroundColor | `#222222` / `#E7E7E7` / `#FFFFFF` | 夜航 canvas / ink / on-primary | 并入夜航字典 |
| LightSeparatorColor / DarkSeparatorColor | `#222222` / `#E7E7E7` | line（按各自主题取值） | 现值过深，改 line 后需样板页确认分隔可见性 |

### 3.2 退休键（旧青绿家族，阶段 1 改引用后删）

`AccentColor #00857D`、`GreenColor #00A69C`、`LightGreenColor #83D01B`、`ActivityIndicatorColor #00857D`、`DefaultAccentColorColor #1FAECE` → 全部并入 primary 系。

### 3.3 保留不动

`WhiteColor` / `BlackColor` / `InverseTextColor`（打印与反色基础）、`EntryBackgroundColor` / `ListViewBackgroundColor` / `ThemeListViewBackgroundColor`（Transparent 结构键）、`DefaultButtonClassBorderColor` / `DefaultButtonClassTextColor`（控件结构）、`CurrencySymbol`（非颜色）。

## 四、网页端对应（app.css 变量 → Token）

LAYER 1/2 结构保留，主题值另起 LAYER 2b：晨光默认值写在 `:root`，夜航在 `[data-theme="night"]` 整组覆盖；素纸留阶段 3。

| 现有变量 | 新 Token | 说明 |
| --- | --- | --- |
| --color-surface / -2 / -3 | surface / surface-2 / surface-3 | 直接对应；夜航块已重指，晨光默认层不重指 |
| --color-ink / -2 / --color-muted | ink / ink-2 / muted | 需补 muted-2；夜航已重指 |
| --color-line / -strong | line / line-strong | 直接对应；夜航已重指 |
| --color-success(-tint) / --color-danger(-strong/-tint) | success / danger 系 | 夜航把 danger-strong 接到 danger-hover（新增 1 键，见决议点 3）；晨光默认层仍留旧值，阶段 1 收敛 |
| --accent（现指向墨色） | **保持单色 storefront 现状** | 顾客商城的克制单色是既定设计；主题化时 accent 语义键仅在经营/财务端启用朱砂，顾客端交互色继续用 ink。见决议点 2 |
| --brand-green(-strong/-tint) | primary / primary-hover / primary-tint | LAYER 1 原色层 |
| --focus / --ring | focus | 夜航 focus 8.69（对 canvas） |
| --pos-green（pos-workspace.css 局部） | 停用，改 primary 派生 | 阶段 1 |
| 缺失键 | canvas、accent(-tint)、warning(-tint)、info(-tint)、zebra、scrim、muted-2 | 22 号已在 LAYER 2b 补齐；canvas 已落到经营壳（5.1） |

## 五、三样板页实施范围（评审通过后执行）

| 样板页 | 端 | 范围 | 验证点 |
| --- | --- | --- | --- |
| 经营工作台 | WebApp | 工作台页及其共用 css 改 var()；不动业务逻辑 | 卡片三级表面、待办朱砂、状态色语义 |
| 凭证录入 | WebApp | voucher-entry.css 热点 54 行改 Token；借贷/差额/合计 | 金额等宽右对齐、负数朱砂带符号、合计上边线 3px double（下边线按 38 号 5.7 留阶段 1） |
| POS 收银 | MAUI Windows | ShopPosView 分部面板色改资源引用＋DynamicResource 试点；同组描边按钮并分段 | 夜航真机可读性、紧凑密度、一屏主按钮 ≤1 |

样板页只动颜色引用与既定组件增强，不改字号、不改业务校验。每页留改造前后截图对照；POS 需真机夜班灯光走查。样板页通过 → 按 38 号清单分面推广；不通过 → 回改本表。

### 5.1 实施落点与未接项（WK-20261207-24 补）

- **工作台**：canvas 落到经营壳（`body:has(.operations-workspace)`，见 `workspace.css`），页面底与卡片形成三级表面；顾客商城、维护/消息/我的壳不受影响。
- **夜航**：`[data-theme="night"]` 同时重指 LAYER 2 语义键（`--color-surface/-ink/-line/-success/-danger` 等），body、页头、输入框与卡片一并转深；24 号已用无头 Chrome 对照截图核验（晨光／夜航各一张，样式级）。
- **待办朱砂已接（WK-20261207-25）**：工作台「财务期初」的待办清单改用 `.workspace-todo`（左侧 `--price-accent` 竖线＋`--price-accent-tint` 底），文字仍用正文色保证可读；warning 继续只用于待核对、需注意，不与待办混用。
- **未接**：浏览器真实页面实点与改造前后截图、POS 真机夜班走查；主题切换入口属阶段 2。

## 六、决议点（2026-12-07 已全部确认）

1–4 由用户选定推荐项；5 按建议采纳（danger-hover 新增，28→29 键）。以下保留原议题供追溯；键数按修订后的 29 键（另 2 个交互叠加键）理解：

1. **本表 29 键与三套色值是否定稿**（对比度已全绿，差异见第一节与 1.1）。
2. **顾客商城交互色**：维持现状单色墨（--accent=ink），朱砂 accent 只进经营/财务/价格场景？（建议维持，避免顾客端视觉变闹。）
3. **danger-hover 新增键**：现 --color-danger-strong 承担悬停，建议新增 danger-hover 语义键并入 28→29 键，还是继续复用 danger-strong？（建议新增，语义清晰。）
4. **分隔线降深**：LightSeparatorColor 现值 `#222222` 极深，改 line `#E3DCCE` 后分隔感变弱，是否接受？（建议接受，配合表面三级分层；样板页实证。）
5. **三样板页端别分配**：工作台/凭证走 WebApp、POS 走 MAUI（如上表），还是三页都先做 WebApp 以降低首轮风险？（建议按上表，POS 是夜航最大风险点，宜早验。）

## 七、边界与不动项

- 打印/小票/导出、地图瓦片、节日主题、店铺 ThemeColor：不接主题（38 号清单第 6 节）。
- 字号层级、AI 弹窗布局模板、状态色语义：不动。
- 晨光默认层不重指 LAYER 2 语义键，顾客商城与未迁移页面维持现有观感；夜航只在样板页作用域（`[data-theme]`）生效，切换入口属阶段 2。
- 本阶段不解除 `App.xaml.cs:66` 强制 Light（属阶段 2）；不改业务逻辑与字号。
- 工作区 WK-20261206-10/11 等未提交改动不触碰、不混提。

---

复算脚本：`tmp/wk22-contrast.py`（41 组色对，WCAG 2.x）、`tmp/wk24-values.py`（24 号复核：夜航 muted-2、danger-hover、line-strong／focus 实测）；均为会话临时文件，不入库。旧键核对来源：`src/ClientApp/Resources/Styles/Colors.xaml`（50 键逐键读过）。