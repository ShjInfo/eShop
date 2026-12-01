# 平台事务分组、权限与提案店铺归属

2026-11-21，在主仓库 `D:\netmaui\eShop` 实施。本记录与对应功能、测试和证据一并提交。

## 菜单与 Windows 实测

经营侧栏新增统一顶级分组「平台事务」，包含「商家议事会」「平台公开月度账本」，不再平铺重复入口。支持展开、收起、搜索和选中子项自动展开，并保存展开状态。两个页面继续保留本店 Logo／名称、用户名、私信、购物车和退店。

使用 shjinfo、本机后端验证：[收起](evidence/governance-access/windows-platform-affairs-collapsed.jpg)、[展开](evidence/governance-access/windows-platform-affairs-expanded.jpg)、[月度账本](evidence/governance-access/windows-platform-affairs-ledger.jpg)、[查询结果](evidence/governance-access/windows-ledger-authorized-query.jpg)、[议事会](evidence/governance-access/windows-platform-affairs-committee.jpg)。账本查询通过鉴权，提示该月尚未发布；未发布账本、创建提案或执行表决。

实际运行新版：`artifacts/windows-platform-affairs/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，PID 63536；旧验收程序已关闭，无需重启。Android 模拟器现有 120 包不含本轮变更，未安装真机。

## 服务端权限

所有读取均要求有效 Registered 身份，排除 Guests。商家还需 ShopAdministrator 角色及数据库中有效、未禁用店铺的真实所有权；只提供角色或伪造 shopId 不足以授权。

| 身份 | 平台／集采账本、CSV／PDF | 议事会读取 | 发起、附议和投票 |
| --- | --- | --- | --- |
| 游客、普通客户、无有效店铺的商家角色 | 拒绝 | 拒绝 | 拒绝 |
| 真实店主 | 允许 | 允许 | 还须有效委员身份及原有流程条件 |
| Investors、PlatformLedgerReaders | 允许 | 不额外授权 | 不额外授权 |
| PlatformAdministrators、Administrators | 允许 | 允许 | 管理动作按原权限；不冒用店铺发起身份 |

集采 public/ledger 同样鉴权，避免绕过治理账本限制。读取角色不获得发布权限。新增投资人／账本读者角色仅定义，未自动分配；本机 Identity 数据库核对两角色当前各 0 人。

## 提案归属与审计

创建时服务端校验并锁定本店所有权，保存 shop_id、shop_name 快照和账号作者；忽略客户端伪造店名。未传店铺时仅在真实所有店铺唯一时兼容推导。店名更改不改写历史快照。附议、投票重新校验店主身份，失去店铺后不得继续操作。

审计保存操作店铺 ID／名称；投票详情时间线同时隐藏投票人的账号和店铺，避免通过新字段泄露身份。Schema 为幂等新增，历史提案不猜测归属，保留空值并在界面明确显示未记录。

本机平台 API 与 Identity 已通过 Aspire 重建、重启。[提交前只读快照](evidence/governance-access/local-readonly-snapshot.txt)核对 platformdb 四个新增提案／审计字段、两个新增角色及实际运行程序路径；未修改本店资金、营业状态或正式切换营业库。

## 验证与限制

- [客户端单测](evidence/governance-access/client-tests.txt)：599/599 通过，包含分组、鉴权请求及店铺归属契约。
- [后端专项](evidence/governance-access/api-targeted-tests.txt)：4/4 通过，使用隔离 PostgreSQL 和真实 HTTP，覆盖身份矩阵、导出、伪造归属、迁移、审计及投票隐私。
- [Windows 构建](evidence/governance-access/windows-build.txt)：0 警告、0 错误。
- [本机平台 API](evidence/governance-access/local-api-rebuild.txt)、[Identity](evidence/governance-access/local-identity-rebuild.txt) 重建成功。
- [较早完整后端套件](evidence/governance-access/api-full-tests.txt)：161 项，152 成功、8 失败、1 跳过。失败涉及供应商、独立部署包、币种、附近店铺、结算、组合分享和地图配额流程；尚未用改前基线判定原因，不将其认定为历史问题。跳过项缺少外部 Windows PostgreSQL 安装包配置。后续新增专项后未重跑完整套件。

后续已完成这 8 项的[改前基线对照](governance-backend-baseline.md)：改前、改后相同 8 项失败，本次提交新增 0 项；其中配额测试仅提高独立测试库连接容量后，两版均通过。上文保留为首次验收当时的记录，完整后端套件仍未再次全量复跑。

再后续已完成[测试前置条件修复与完整重跑](platform-backend-test-fixtures.md)：163 项，162 通过、0 失败、1 跳过（外部 Windows PostgreSQL 发布包未配置）。原来 8 个失败项全部通过；独立测试库容量与清理日志已归档。

测试与重建日志保留工具原始输出（包括空行中的尾随空格）。源代码和文档的暂存差异检查通过。提交只收录本轮治理功能及证据，同文件内开店向导、地图用量等其他改动仍留在工作区。验收构建和测试基于本记录所述主仓库完整工作状态，不宣称已在干净检出中独立复验该提交。

正式启用、营业库切换、真机安装未执行；地图与品牌已有改动保留，华为云 443 继续搁置。
