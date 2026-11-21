# 商家议事会与平台月度账本：店铺后台入口及顶栏

2026-11-21，在主仓库 `D:\netmaui\eShop` 实施。

## 本轮完成

- 显示名统一为「商家议事会」，同步界面和可维护文本源稿；历史截图、原始验收日志保留原样，未改写已生成的二进制文档。
- 商家议事会和平台公开月度账本从平台「我的」移到经营后台菜单。导航携带当前经营店铺 ID，页面接收并传给共用经营布局，保留本店 Logo／首字标志、店名、账号、私信、购物车和退店。
- 两个页面使用 `AdminNavigationHost`，消除默认 Shell 大标题和返回箭头，保留经营侧栏、TabBar、顶栏收起及恢复功能。
- 内容仍为平台提案和平台账本，不改为本店的财务账本；不执行提案创建、表决、账本发布或正式启用。

## Windows 验收

使用本机后端、现有 shjinfo 会话，从「经营」进入山海经信息，菜单搜索「议事」「账本」后分别打开。

| 页面 | 结果 | 证据 |
| --- | --- | --- |
| 修复前商家议事会 | 默认 Shell 大标题及返回箭头 | [修复前](evidence/governance-platform-header/01-before.jpg) |
| 店铺后台商家议事会 | 山海经信息与 shjinfo 顶栏完整，无系统大标题和返回箭头；侧栏保留 | [议事会](evidence/governance-platform-header/02-shop-committee.jpg) |
| 店铺后台平台公开月度账本 | 同样保留本店身份，内容为平台／集采页签、月份、查询和导出控件；未查询或导出 | [月度账本](evidence/governance-platform-header/03-shop-ledger.jpg) |

Windows Debug 构建 0 警告、0 错误；客户端单测 596/596 通过。[构建日志](evidence/governance-platform-header/windows-build.txt)、[单测日志](evidence/governance-platform-header/client-tests.txt)。本轮未重新安装 Android；模拟器现有 120 包不包含这次布局与菜单调整，真机未安装。

实际 Windows 程序为 `artifacts/windows-governance-shop-final/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，旧验收窗口已关闭，当前停在店铺后台的平台月度账本，无需重启。

## 业务边界与后续实现

用户确定：商家代表本店参与平台事务；账本只面向商家及平台授权的特定角色，例如投资人；普通客户建议属于另一流程。

后续已完成商家／明确授权账本读者的服务端鉴权，以及提案发起店铺快照、操作审计和投票身份保护。两个入口已归入可展开的统一顶级分组「平台事务」。最新构建、实际运行路径及测试限制见[平台事务权限与归属验收](governance-access.md)，本页上面的 596 项测试及旧程序路径保留为此前阶段记录。

店铺正式启用、营业库切换均未执行。其余地图、品牌改动保留，华为云 443 继续搁置。
