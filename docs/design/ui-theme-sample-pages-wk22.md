# 主题阶段 0 · 三样板页实施与验收记录

2026-12-07，WK-20261207-22。承接 [Token 定稿评审表](ui-theme-token-final-review.md)（五项决议已全部确认）。本轮实施三样板页的颜色 Token 化，**只改颜色引用与合计行双线，不改业务逻辑、字号与状态语义**。

## 一、实施范围

### 1.1 网页端（WebApp）

| 文件 | 改动 |
| --- | --- |
| `wwwroot/css/app.css` | :root 新增 LAYER 2b 主题 Token 层（晨光默认值 31 键，含 danger-hover、state-hover/pressed）；新增 `[data-theme="night"]` 夜航整组覆盖＋color-scheme。既有 LAYER 1/2 与顾客商城 `--accent`（单色墨）不动；朱砂语义键命名 `--price-accent` 避免覆盖 |
| `wwwroot/css/workspace.css` | 工作台/共用壳全部裸色改 var()（约 50 处）；**留存试点段落（生活小贴士/消费日历，146–192 行）按确认口径保留原样**，加注释标记归 WK-20261206-10/11 收尾收敛 |
| `wwwroot/css/voucher-entry.css` | 凭证/附件弹层全部裸色改 var()（约 54 处）；合计行 tfoot 增加上下双线语义（border-top: 3px double）；金额等宽右对齐原已具备，保留 |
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

- **浏览器实点与截图对照**：工作台、凭证两页的改造前后截图、夜航切换实测未做。环境核实（2026-12-07）：本机 5045 端口由 Aspire run-controller 监听但 HTTP 请求超时；正在运行的 WebApp 是 `D:\eShop-Releases\prod-2026.12.06` 发布版（不含本次改动），不能用于验收。需另起开发实例（不动生产进程）＋浏览器登录经营账号后走查。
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