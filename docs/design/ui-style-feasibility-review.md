# 界面全面复审与全局多风格可行性建议

2026-12-07，WK-20261207-19。承接 [界面风格审视与可换主题建议](ui-style-and-themes.md)（WK-20261204-37）与 [界面主题改造清单](ui-theme-tokens.md)（WK-20261204-38）。**本轮只出建议，不改代码、样式与资源。**

已确认（2026-12-07）：防漂移规矩写入 AGENTS.md「界面颜色与主题防漂移」节；留存试点新页面在该工作收尾提交前顺手收敛（均 WK-20261207-21）。阶段 0 启动仍待确认。

用户问题：对项目界面全面审查；想在全局设定几组风格，能不能行。

## 一、结论

**能行，而且比 12-04 评估时更接近落地。** 三组风格（晨光／夜航／素纸）维持你 12-04 已确认的分配不变：默认晨光；夜航进 POS；素纸先给经营与平台财务，顾客端暂不提供。

- 网页端：`app.css` 已有两层变量结构（LAYER 1 品牌原色 → LAYER 2 语义 Token），约 550 处 `var()` 消费，改造成三组 `[data-theme]` 变量即可全局换肤，**风险低**。
- 客户端：颜色集中在 `Colors.xaml`（50 个键），但消费端几乎全是 `StaticResource`（约 1,100 处），运行时换值不刷新；真正的工程量在**绑定方式改造与代码构建页面收敛**，不在选颜色，**风险中**。
- 12-04 之后新代码出现分化：平台财务、商品模板等新页面靠隐式样式、零裸色（好样板）；留存试点新页面（交易提醒、消费日历）又回到硬编码。**再不定规矩，长尾会继续变长。**

## 二、本轮复核（只列可核对的事实）

### 2.1 量级与漂移

- `src/ClientApp`（xaml／cs，排除 obj/bin）：**839 处六位 hex 引用、372 个不同色值**（本轮脚本口径）。12-04 客户端约 385 个不同色值，三天内不同色值略降、引用数上升——新页面仍在引入裸色。
- WebApp：含 hex 的行约 **730 行**（wwwroot 全局 css 约 515、`.razor.css` 约 213、razor 内联 4；按行计，与 12-04 按出现次数的口径不同，不能直接相减）。最集中：`private-chat/chat.css` 95、`workspace.css` 64、`voucher-entry.css` 52、`operations-navigation.css` 42、`street-map-discovery.css` 40。
- 网页端已有变量消费约 **550 处 `var(--`**；全 WebApp **无** `data-theme`、`prefers-color-scheme` 或深色代码（仅 `prefers-reduced-motion`）。

### 2.2 客户端：换肤的三个真实障碍

1. **强制浅色仍在**：`App.xaml.cs:66` 无条件 `Current.UserAppTheme = AppTheme.Light`（54/58/61 行是验收/预览专用条件分支，属合理冻结）。全仓 `AppThemeBinding` 约 185 处（31 文件）、代码 `SetAppTheme*` 约 104 处（33 文件）的深色分支依旧不可达——已付成本未收货，与 12-04 结论一致。
2. **静态绑定占绝对主导**：XAML 中 `StaticResource` 约 1,100 处（46 文件），`DynamicResource` 仅 20 处（7 文件）且多为本地化文案；颜色只有 `CatalogBackgroundColor` 一个键走动态。**这是"全局设几组风格"在客户端的最大技术门槛**：StaticResource 在加载时取值一次，之后换字典不生效。
3. **代码构建页面硬编码**：POS 13 个分部（`ShopPosView*.cs`）、`PosMemberCheckoutPage.cs`（13 处 hex）、`TradeReminderPage.cs`、`ProfileConsumptionCalendarView.cs` 等用 C# 直接 `Color.FromArgb`／`SetAppThemeColor`。这些页面不吃资源字典，必须逐处改为资源引用或订阅主题变更。

### 2.3 客户端：已有的可复用资产

- `Services/Theme/Theme.shared.cs` 是空壳（仅 `SetStatusBarColor` 空实现）——主题服务的落点已预留。
- `CatalogAppearance.Apply` 已演示"运行时替换 `Application.Resources` 键值"模式，配合 `SettingsService` 的 Preferences 持久化（285–288 行）与 `SettingsViewModel` 的"跟随系统"选项——**切换、持久化、生效的雏形都在**，只是只覆盖一个背景色键。
- `AdminListStyles.xaml`（38 键）已在 `App.xaml` 全局合并；`BusinessPageTypography` 是 C# 常量（16/14/14/13/12/11），与主题正交，不需要动。
- 新样板：`ShopFinanceCashflowView`、`PlatformProductTemplateViews` 零 hex，靠隐式样式与 `ShopFinancePage` 基类——证明"新页面不写裸色"在本项目可行。

### 2.4 网页端：结构已对，缺三组值

- `app.css:240–340` 的 `:root` 已是 LAYER 1／LAYER 2 结构，注释明确"Re-point these to re-theme"。缺的是 `[data-theme]` 三组覆盖、`color-scheme` 声明和首屏注入。
- 9 个布局母版共用 `WorkspaceLayout`/`HeaderBar`，品牌横标在 `HeaderBar.razor:7–8`——主题注入点集中，一处改动全局生效。
- POS 网页版独立一套 `pos-workspace.css`，第 1 行 `--pos-green:#176c59` 局部变量＋约 29 行硬编码绿——需并入全局 Token 派生。
- 打印冻结点已存在：`inventory-print.css`、`platform-finance.css:103`、`chat.css:227`、协议预览 `.razor.css:72` 的 `@media print`。
- **修正 12-04 清单的一处事实**：店铺 `ThemeColor` 在 WebApp 只透传保存（`WebShopMedia.cs`），**网页端并不渲染**；实际渲染仅在 MAUI 客户端（`CatalogViewModel`→`StorefrontAccent`→详情页）。因此"店铺主题色与全局主题冲突"的风险面比原估小，只需管住客户端店铺页。
- 39 个 `.razor.css` 作用域样式是已知陷阱（WK-20261201-15：子组件标记不带 scope 属性导致失配）。主题变量必须放全局 css，页面级只留专属样式。

### 2.5 与业务约定的关系

- 字号层级（16/14/13/12/11）是 AGENTS.md 确认的业务规范，**主题不碰字号**；素纸的"高对比"靠墨色与线宽，不靠放大。
- AI 弹窗布局模板（`AiQuestionComposer`/`AiGuidancePresentation`）已确认统一，主题化时只换 Token，不改布局。
- 节日主题（festive-red 等）是运营数据驱动，与外观主题正交，保留。

## 三、全局风格设定：推荐机制

### 3.1 一个设置项，三组风格＋跟随系统

沿用 12-04 已确认口径：**外观 = 跟随系统（默认映射：浅色→晨光、深色→夜航）／晨光／夜航／素纸**。素纸仅经营端与平台维护可见。不做独立"深色开关"，不做皮肤商店。

### 3.2 客户端（MAUI）

1. 把 `Theme.shared.cs` 空壳实现为 `ThemeService`：持有当前风格，暴露 `Apply(theme)` 与 `ThemeChanged` 事件；启动时读偏好，解除 `App.xaml.cs:66` 的强制 Light（验收/预览条件分支保留）。
2. 三组风格各建一个 `ResourceDictionary`（Colors.Dawn/Night/Paper.xaml），键名与现 `Colors.xaml` 对齐；切换时**整体替换合并字典**，而不是逐键改值。
3. **颜色/画刷消费改 `DynamicResource`**：这是生效前提。约 1,100 处 StaticResource 中颜色相关部分需迁移（可脚本辅助＋人工复核语义）；非颜色资源（模板、样式）不必动。
4. 代码构建页面：`Color.FromArgb(...)` 改为 `Application.Current.Resources[key]` 取值，并订阅 `ThemeChanged` 重刷；`SetAppThemeColor` 调用点统一走 ThemeService。POS 与留存新页是热点。
5. 已有的 184 处 `AppThemeBinding` 深色分支**不要删**：夜航落地时它们直接复活，是现成资产；但需逐页核对深色值与新 Token 的一致性。
6. 持久化沿用 Preferences（经营端跟终端）；顾客端跟账号的口径不变，服务端保存。

### 3.3 网页端（Blazor）

1. `app.css` 增加 `[data-theme="dawn|night|paper"]` 三组变量覆盖＋`color-scheme`；LAYER 1/2 结构不动。
2. 服务端渲染时把 `data-theme` 写到 `<html>`（避免首屏闪白），客户端偏好兜底；切换只改属性，CSS 变量天然全局生效，**无需改绑定方式**。
3. 热点 css（chat 95、workspace 64、voucher-entry 52、operations-navigation 42、street-map 40）与 39 个 `.razor.css` 的裸色改 `var()`；`--pos-green` 停用改全局派生。
4. 打印/导出/地图瓦片/节日样式不接主题，`@media print` 冻结点加注释标记。

### 3.4 防漂移规矩（比换肤本身更急）

- 新代码禁止裸 hex：只允许出现在主题字典、`tokens` 层、打印样式、节日/店铺数据文件。可加 lint/CI 检查（本轮未实施）。
- 新页面优先走隐式样式＋`BusinessPageTypography`（财务/模板页已验证此路可行）。
- 未提交工作区里 WK-20261206-10/11 的新页面（消费日历、交易提醒、平台消费）仍在加硬编码色——**建议该工作收尾时顺手按 Token 写，避免二次返工**。

## 四、实施顺序（沿用 38 号清单，按本轮复核微调）

| 阶段 | 内容 | 本轮复核后的要点 |
| --- | --- | --- |
| 0 定稿 | Token 表评审＋三个样板页（工作台、凭证、POS） | 先评审再全量；冷灰转暖灰观感变化大，样板页确认 |
| 1 晨光 | 客户端颜色键迁 DynamicResource＋网页三组变量骨架；修对比度硬伤（#9CA3AF 2.54:1 等） | 客户端绑定迁移是最大工作量，脚本辅助＋逐面复核 |
| 2 夜航 | 解除强制 Light；复活既有深色分支并核对；外观设置与持久化；POS 夜班真机走查 | 184 处 AppThemeBinding 是资产不是负担 |
| 3 素纸＋密度 | 经营/平台高对比；舒适/紧凑；图标统一 | 素纸靠线与墨，不改字号 |
| 4 收尾 | 旧键别名删除、lint、手册截图重拍 | 截图基线先冻结再逐面更新 |

验收口径沿用 38 号清单第 7 节（对比度 ≥4.5:1、200% 缩放不截断、切换 <100ms 不闪白、打印/地图像素不变、裸色收敛 ≥95%）。

## 五、风险与不建议做的事

- **最大风险不是颜色，是客户端绑定迁移的回归面**：约 1,100 处 StaticResource 的颜色部分改动态后，需三端逐页截图比对；建议按 38 号清单的分面顺序小步提交。
- 工作区当前有 WK-20261206-10/11 等未提交改动（含消费日历、交易提醒页面），主题改造**不得与其混提**；开工前先确认该工作收尾或明确分界。
- 不做：玻璃/渐变进内容层、每页一主题、主题改状态色语义、为换肤改字号层级、衬线大标题。
- 店铺 `ThemeColor` 作用域限定客户端店铺页头部与主按钮；新店默认值改 `#14532D`、老店不迁移（12-04 已定）。

## 六、需要你拍板的事

1. 是否按本建议启动阶段 0（Token 定稿＋三样板页）？实施需另行授权。
2. 防漂移规矩（新代码禁裸 hex）——已确认（2026-12-07），写入 AGENTS.md「界面颜色与主题防漂移」节，登记 WK-20261207-21。
3. 未提交的留存试点新页面——已确认（2026-12-07）：收尾提交前顺手收敛为资源引用，不留待主题阶段；口径已入 AGENTS.md 防漂移节（WK-20261207-21）。

---

复核方法：两端样式基础设施由只读探查逐文件核实；色值统计为本轮脚本扫描（客户端按出现次数、网页按含 hex 行数，口径已在文中标注）；对比度硬伤引自 12-04 已复算结果，本轮未重算。