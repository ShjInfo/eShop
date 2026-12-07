# 主题阶段 0 · 三样板页实施与验收记录

2026-12-07，WK-20261207-22。承接 [Token 定稿评审表](ui-theme-token-final-review.md)（五项决议已全部确认）。本轮实施三样板页的颜色 Token 化，**只改颜色引用与合计行双线，不改业务逻辑、字号与状态语义**。

**2026-12-07 复核修订（WK-20261207-24）**：接续复查时发现夜航只覆盖 LAYER 2b、页面主体仍是浅色，且 canvas 未落地。第一轮记录保留，改动处已就地注明，汇总见第六节（夜航接线、canvas 落到经营壳、夜航 muted-2 改值、样式级截图核验）。

## 一、实施范围

### 1.1 网页端（WebApp）

| 文件 | 改动 |
| --- | --- |
| `wwwroot/css/app.css` | :root 新增 LAYER 2b 主题 Token 层（晨光默认值 31 键，含 danger-hover、state-hover/pressed）；新增 `[data-theme="night"]` 夜航整组覆盖＋color-scheme。既有 LAYER 1/2 与顾客商城 `--accent`（单色墨）不动；朱砂语义键命名 `--price-accent` 避免覆盖 |
| `wwwroot/css/workspace.css` | 工作台/共用壳全部裸色改 var()（约 50 处）；**留存试点段落（生活小贴士/消费日历，146–192 行）按确认口径保留原样**，加注释标记归 WK-20261206-10/11 收尾收敛 |
| `wwwroot/css/voucher-entry.css` | 凭证/附件弹层全部裸色改 var()（约 54 处）；合计行 tfoot 增加上边线双线（border-top: 3px double；下边线按 38 号清单 5.7 留阶段 1）；金额等宽右对齐原已具备，保留 |
| `wwwroot/css/operations.css` | 经营表格/表单/筛选/AI 弹窗裸色改 var()；原 3 行压缩展开为可读格式，选择器与结构不变 |
| `wwwroot/css/operations-navigation.css` | 经营/维护侧栏、面包屑、通讯录导航裸色改 var()（42 处） |
| `Components/Pages/Workspace/Operations.razor.css` | 未定义变量 `--workspace-border` 回退改 `var(--line)` |
| `Components/App.razor` | workspace.css v7→v8、operations-navigation.css v5→v6 缓存参数 |
| `VoucherEntry.razor` / `PlatformFinanceJournal.razor` | voucher-entry.css v10/v9→v11 缓存参数 |

### 1.2 客户端（MAUI，POS 样板）

| 文件 | 改动 |
| --- | --- |
| `Resources/Styles/Colors.xaml` | 追加 31 个晨光 Token 键（与网页 LAYER 2b 同名同值）；**旧键原值不动**，别名迁移属阶段 1 |
| `Views/ShopPosView.Layout.cs` | 13 处硬编码改 SetDynamicResource：同步提示、相机扫码钮、库存提示、收款主钮、选项卡选中态（新增 ApplyPosTabColors 辅助）、PosPanel 面板、分区折叠标题、商品块、会员弹层遮罩/面板、购物车分隔线 |
| `Views/ShopPosView.cs` | 收款确认弹层、电子小票弹层：面板底色与遮罩改动态资源 |
| `Views/ShopPosView.Mobile.cs` | 完成结账钮、选商品/本单切换钮改动态资源 |
| `Views/ShopPosView.Pickup.cs` | 自提核对卡片描边/底色、遮罩改动态资源 |
| `Views/ShopPosView.ViewMode.cs` | 全视图按钮图标色、边框色改动态资源 |

POS 各分部 `Color.FromArgb`／`SetAppThemeColor` 已清零（Grep 复核）。`PosPanel` 的 color 参数保留签名但统一走 SurfaceColor（历史调用无传参，已核对）。强制 Light（App.xaml.cs:66）本轮不动，属阶段 2；夜航字典未建，POS 当前仅晨光值生效。

## 二、验证结果

| 项 | 结果 |
| --- | --- |
| WebApp 编译 | 0 警告 0 错误 |
| ClientApp Windows 编译 | 首轮 9 个 CS0103（动态资源属性需类型限定名），修正后 0 警告 0 错误 |
| WebApp 单元测试 | **191/191 通过**（dotnet test 命名管道握手受本会话环境限制，按既有绕行直接执行测试程序集；WK-20261207-20 记录的 5 项租赁临时目录失败本轮未复现） |
| 裸色残留 | POS 分部 0；四个网页样板 css 0（workspace.css 留存试点段落 15 处为**有意保留**，已注释标记） |
| 对比度 | 定稿表 41 组复算全绿（见评审表）；样板页未引入新色值 |
| ClientApp Android 编译 | **0 错误**、3 条既有 XA4301 原生库重复警告（与历史记录一致）；`-p:MapProvider=Google` 显式指定，全量约 6 分钟 |

## 三、未完成验收（如实保留）

- **浏览器实点与截图对照**：工作台、凭证两页的改造前后截图、夜航切换实测未做。环境核实（2026-12-07）：本机 5045 端口由 Aspire run-controller 监听但 HTTP 请求超时；正在运行的 WebApp 是 `D:\eShop-Releases\prod-2026.12.06` 发布版（不含本次改动），不能用于验收。需另起开发实例（不动生产进程）＋浏览器登录经营账号后走查。~~样式级夜航~~：24 号已用无头 Chrome 对真实 css 渲染晨光／夜航对照（见第六节），只证主题层与经营壳配色，不等于真实页面实点。
- **POS 真机走查**：Windows 实机运行、夜班灯光下可读性、选项卡/弹层交互未实测；编译通过不等于业务验收。需启动含本次改动的客户端实例；真实收款/入账操作不在走查范围，只验观感与交互。
- ~~Android 编译~~：已完成（见上表），POS 移动端分部改动双目标编译均通过。
- 打印/导出/地图像素一致性：本轮未触碰相关样式，无需复验，但阶段 1 全量时需按清单执行。

## 四、边界遵守

- 工作区 WK-20261206-10/11 等未提交改动（消费日历、交易提醒、平台消费、Profile 等）**未触碰、不混提**；本次提交仅含上表文件。
- 顾客商城交互色维持单色墨；朱砂只进经营/财务语义键，未在顾客端启用。
- 字号、AI 弹窗布局、状态色语义、业务校验均未改。

## 五、下一步

1. 用户评审三样板页观感（建议先浏览器实点工作台/凭证，再 POS 实机）。
2. 通过后按 38 号清单分面推广（阶段 1）；夜航字典与外观设置属阶段 2。
3. 留存试点页面收敛仍归 WK-20261206-10/11 收尾。

## 六、复核修订（WK-20261207-24）

接续复查（含独立 WCAG 复算与逐文件核对）发现两处会让样板页验收不成立，已在本轮修掉：

| 问题 | 原状 | 处理 |
| --- | --- | --- |
| 夜航只覆盖 LAYER 2b | `[data-theme="night"]` 只改 31 个新键，body／页头／输入框仍读 `--color-*`，切夜航得到"白底深卡片"的半暗页 | 夜航块内同时重指 `--color-surface/-2/-3`、`--color-ink/-2`、`--color-muted`、`--color-line/-strong`、`--color-success(-tint)`、`--color-danger(-strong/-tint)`（danger-strong→danger-hover）、`--accent-contrast`；晨光默认层不重指，顾客商城维持原样 |
| canvas 未落地 | `--canvas` 全站只用在一处视频背景，页面底仍是 `--color-surface` 白色，三级表面不成立 | `workspace.css` 增加 `body:has(.operations-workspace) { background: var(--canvas) }`，只命中经营壳 |
| 夜航 muted-2 不达标 | `#8A988F` 在 surface-3（选中行）仅 4.07:1 | 改 `#94A09A`，surface／surface-2／surface-3 为 6.06／5.38／4.53 |
| danger-hover 无定稿值 | 实施自选 `#8C1D18`／`#F6BDB7` | 补入定稿表并补素纸值 `#6E1712`（9.11／10.07／11.70） |
| 待办无朱砂 | `--price-accent` 全站零引用，工作台待办用灰色，评审 §5 的「待办朱砂」验收点无从体现 | 工作台财务期初待办清单改用 `.workspace-todo`（朱砂竖线＋朱砂浅底，文字仍用正文色）；`Operations.razor` 相应加类名；warning 继续只管待核对／需注意 |

**样式级核验（24 号）**：用无头 Chrome 加载真实 `app.css`＋`workspace.css`＋`voucher-entry.css`＋`operations.css`＋`operations-navigation.css`，渲染工作台与凭证的综合样张，晨光／夜航各一张。结果：晨光为暖纸底＋白卡＋选中行浅绿；夜航为深底＋深卡＋浅字、主按钮浅绿底深字，页头与页面底同步转深，不再出现白底深卡。25 号补待办朱砂后重拍：待办块呈朱砂竖线＋浅底，夜航下为深红底＋浅朱砂竖线，文字清晰。核验页 `tmp/wk24-theme-preview.html`、截图 `tmp/wk24-dawn.png`／`tmp/wk24-night.png` 均为会话临时产物，不入库。

**POS 动态资源核验（25 号）**：新增 `tests/ClientApp.UnitTests/Views/PosThemeResourceTests.cs`，在 MAUI 测试宿主里按生产调用顺序（先 `SetDynamicResource`、后挂页面）验证：

| 测试 | 结果 |
| --- | --- |
| POS 五分部引用的资源键全部存在于 `Colors.xaml` | 通过（无缺失键） |
| `Border.Stroke`（Brush 属性）接受 Color 资源并转为 Brush | 通过，描边为 `#E3DCCE` |
| 按钮 `BackgroundColor`／`TextColor` 由资源解析 | 通过，`#14532D`／`#FFFFFF` |
| `FontImageSource.Color` 作为 `Button.ImageSource` 时解析 | 通过，`#5B6B60` |

即此前担心的两处运行时转换（Color→Brush、非视觉对象动态资源）在 MAUI 宿主上均成立，POS 描边与全视图图标不会丢色。真机渲染观感仍需实机确认。

**测试与编译（25 号）**：`dotnet build src\WebApp\WebApp.csproj` 0 警告 0 错误（含本轮 Razor 改动）；ClientApp 单测 **881/881**（新增 4 项；另 11 项因 `E:\Temp` 无写权限失败，改用可写临时目录后全部通过）；WebApp 单测 **191/191**。

**仍未做的**：POS 夜班灯光现场确认（物理条件）。素纸 tint 需改描边、网页圆角 8→6 两项已记录为阶段 3／阶段 1 待办（见评审表第二节补充口径）。

**真实页面验收（WK-20261207-28 补）**：本机 `http://localhost:5045` 以店主 `shjinfo` 实点，工作台（财务期初已开账、经营概览、日报表、本店待办与库存）与凭证录入（记账凭证表格、合计、附件区）均正常渲染，配色为定稿主题；改造前后对照通过临时换回旧 CSS 完成并已恢复。截图为 `tmp/wk28-before-workbench.png`、`wk28-after-workbench.png`、`wk28-before-voucher.png`、`wk28-after-voucher.png`（会话临时产物，不入库）。当日日数据因数据库恢复（见 WK-26）为 0，页面结构、配色与状态色语义不受影响。

**POS Windows 实机走查（WK-20261207-29 补）**：用本机 Debug 客户端（`-p:EshopIdentityBase=http://localhost:5223` 指向本机身份服务、网关 11632）以店主 `shjinfo` 登录，1440×753 窗口进入「经营 → 订单管理 → 门店 POS」。结果：

| 检查点 | 结果 |
| --- | --- |
| POS 首页（店铺名、班次状态、显示货币、四个分部选项卡） | 正常；选项卡选中态为主色底＋主按钮文字色（`ApplyPosTabColors` 生效） |
| 商品区与购物车（商品块、本店小计、应收、收款主按钮） | 正常；加购后小计/应收/收款同步，一屏主按钮仅一枚（收款） |
| 班次与交接（当前班次、开班期初现金、查看班次 X/Z、关班交接与日结） | 正常，分区卡片与描边可见 |
| 全视图 | 正常收起顶栏、标签栏与侧栏，POS 占满窗口；恢复视图图标（FontImageSource 动态资源）显示 |
| 紧凑密度 | 商品块与表格紧凑排布，与本轮行高约定一致 |
| 夜班灯光 | **未验**：物理环境条件，需真实夜班灯光下人工确认 |

截图：`tmp/wk30-pos-main.png`（POS 首页）、`wk30-pos-cart.png`（加购后）、`wk30-pos-shift.png`（班次与交接）、`wk30-pos-fullview.png`（全视图），会话临时产物不入库。走查未做真实收款/入账结算，购物车演示商品未结算；未修改账号或店铺数据。

**POS 其他未验**：真机夜班灯光、打印机/扫码枪/钱箱等硬件、Android POS 实机（本轮只走 Windows）。

**边界**：仍不改字号、业务逻辑与状态色语义；顾客商城不重指 LAYER 2；工作区 WK-20261206-10/11 改动未触碰。
