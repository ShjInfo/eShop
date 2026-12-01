# 平台事务提交：8 个后端失败的改前对照

2026-11-21，在主仓库 `D:\netmaui\eShop` 完成，仅调查与记录，未修正业务代码或测试断言，未提交本轮文档。

## 结论

平台事务提交 `5b7943e` 未新增这 8 项失败。相同前置条件下，改前 8/8 失败，改后 8/8 失败，测试名、错误类型和失败位置一致。7 项属于提交前已有的测试数据／前置条件不匹配，1 项属于 PostgreSQL 测试容量不足。

这里的“改前”指**提交前主仓库的实际工作状态**，包括早先已有的未提交改动，不能把它等同于干净的 `f194b63` 检出。尤其“一名客户只能拥有一家店”的约束仍是此前未提交工作，不属于 `5b7943e`，它造成其中 4 项测试的旧数据准备方式失效。

## 对照方法与边界

- 改后：当前主仓库代码，HEAD `5b7943e`，原有其他未提交改动保持原样。
- 改前：仍从同一主仓库项目构建，仅用 MSBuild 编译覆盖恢复本次提交涉及的后端 4 个旧 `.cs` 文件、`Schema.sql` 和测试宿主 `ShopApplicationTests.cs` 到父提交 `f194b630e114ea324dea20811706940f3c4ea819`；排除新增的 `GovernanceAccess.cs`、`GovernanceShopAccessTests.cs`。本次客户端和 Identity 变更不参与此后端测试项目。
- 没有修改、回退或覆盖主仓库文件，没有创建 worktree 或独立检出。改前／改后输出分开存放在 `artifacts/governance-baseline-comparison/before`、`after`。
- 通过 `.targets` 的 `CustomAfterMicrosoftCommonTargets` 注入，基线源码的 Git blob／SHA256 已逐一核验与父提交相同，Schema 仍使用原资源名 `PlatformAdmin.API.Schema.sql`。
- 两轮顺序执行同样的 8 项测试，使用同一个临时 PostgreSQL 容器、相同镜像 `docker.io/ankane/pgvector:latest`、相同默认 `max_connections=100`，各测试自行建立并清理唯一命名的隔离数据库；没有接入营业库或共用本机业务 PostgreSQL。
- 这是这 8 项的定向对照，不是重新运行完整套件，也不代表整个后端不存在其他问题。

## 逐项结果

| 测试 | 改前／改后 | 原因及归属 | 后续处理方向 |
| --- | --- | --- | --- |
| `HostedSupplierRoutesRequireOwnerForListsAndPrivateDocuments` | 均失败：商品创建预期 200、实际 400 | 供货商已创建成功，但测试随后在已启用库存的店铺创建商品，没有传 `ProductKey`。既有 `CreateInventoryProductAsync` 要求稳定商品键。该要求在父提交已存在。 | 为测试商品提供唯一稳定键，继续验证供货商及条码断言。 |
| `CommonPackageIsCachedPublicAndOnlyShopConfigurationRotatesCredentials` | 均失败：503 | 测试的假安装包文件清单遗漏 `postgres/bin/pg_restore.exe`，既有打包器已要求该文件。父提交中已存在该要求。 | 补齐测试资产，不放宽真实安装包完整性检查。 |
| `SelfHostedExternalRouteIsArchivedButPlatformAlwaysUsesInternalRoute` | 均失败：店主不能创建第二家店 | 同一测试将同一 owner 用于两个不同店铺，违反早先未提交的唯一店主约束，返回 409。 | 两家店使用不同客户，保留路由归档与平台内部路由断言。 |
| `CurrencyConfigurationPersistsInheritsPlatformAndEnforcesOwnership` | 均失败：23505 `ux_shop_oneowner` | `Shop()` 使用同一个 `ownerId` 连续插入两店，触发早先未提交的唯一索引。 | 分别建立店主并保持越权断言有效。 |
| `EndpointFiltersRanksCapsAndCachesPerShop` | 均失败：23505 `ux_shop_oneowner` | 特色商品测试的两个店铺共用一个 owner，触发同一旧工作区约束。 | 为不同店铺分配不同店主，继续验证筛选、排序、上限和缓存隔离。 |
| `EnabledCheckoutWithoutDefaultWarehouseFailsWithoutCreatingOrder` | 均失败：加购先报库存不足 | 测试先取消默认仓库，再尝试加购；既有加购逻辑从默认仓库读取可用库存，失去仓库后数量为 0，因此没有进入原本要测的 Checkout。父提交已有该逻辑。 | 先正常加购，再取消默认仓库，然后验证结算 503 且订单／预留未创建；保留购物车断言。 |
| `RealHostedSharesSeparateShopsAndRejectUnpublishedBundleParts` | 均失败：23505 `ux_shop_oneowner` | 两家分享验收店共用同一 owner，触发早先未提交的唯一索引。 | 两店分别建立店主，再继续验证真实商品和组合分享隔离。 |
| `AppliesQuotaConcurrentlyAndClosesOveragesAtShanghaiMonthEnd` | 均失败：53300 `too many clients already` | 测试关闭连接池、发起 100 路并发，加上已打开的夹具／管理连接，触及默认 100 连接上限。 | 为并发集成测试提供独立且足够的数据库连接容量，不降低业务断言来消除报错。 |

## 配额容量复核

仅将临时测试容器的 `max_connections` 调整为 200，重启该临时容器后重新发现端口，分别运行改前、改后同一个配额测试，**两轮均 1/1 通过**。业务源码、测试源码和断言均未改动，且保留原 100 路并发。测试断言验证 20 次成功、80 次限额拒绝、计数和事件各 100，后续独立店铺、导出和上海月末结转断言也通过。成功日志仅显示通过摘要，测试框架未展开成功用例的标准输出。

重启临时容器后随机宿主端口改变，最初两次探测因沿用旧端口而连接拒绝；已发现新端口重新运行。探测日志保留在本机 artifacts，下面归档的是更正端口后的正式复核日志，不把连接拒绝计入业务测试结果。

## 证据

- [改前编译日志](evidence/governance-baseline-comparison/before-build.txt)：0 编译错误，447 个既有分析器等警告。
- [改前 8 项日志](evidence/governance-baseline-comparison/before-eight.txt)：8 失败，0 跳过，2 分 51.898 秒。
- [改后 8 项日志](evidence/governance-baseline-comparison/after-eight.txt)：8 失败，0 跳过，3 分 27.243 秒，包含本轮改后构建输出。
- [改前容量 200 复核](evidence/governance-baseline-comparison/before-quota-200-confirmed.txt)：1/1 通过。
- [改后容量 200 复核](evidence/governance-baseline-comparison/after-quota-200-confirmed.txt)：1/1 通过。
- [机器可读对照结果](evidence/governance-baseline-comparison/comparison-result.json)、[基线源码核验](evidence/governance-baseline-comparison/baseline-source-verification.json)、[编译覆盖规则](evidence/governance-baseline-comparison/before.targets)、[对照输入](evidence/governance-baseline-comparison/comparison-input.json)。覆盖规则引用的临时源码可从其中记录的父提交提取恢复。
- [早先唯一店主改动快照](evidence/governance-baseline-comparison/preexisting-owner-constraint.patch)、[原因所在源码哈希](evidence/governance-baseline-comparison/unchanged-cause-input-hashes.json)、[父提交原因检索](evidence/governance-baseline-comparison/cause-history.json)。核验前后相关主仓库源码哈希一致。
- [测试容器及数据库清理](evidence/governance-baseline-comparison/cleanup.txt)：测试数据库残留 0，临时容器已删除，本机业务 PostgreSQL 仍运行。

本轮不执行正式启用、营业库切换或真机安装；不需要重启 Windows／业务后端。地图、品牌等已有改动保留，华为云 443 继续搁置。

## 后续修复

随后已修复上述 7 项测试前置条件，并提供连接容量 200 的独立 PostgreSQL 测试入口。库存项还需在结算重新验证库存后再注入仓库故障，不能只交换加购与取消仓库的顺序。完整套件 163 项中 162 通过、0 失败、1 项因缺少外部发布包跳过；见[修复及完整重跑记录](platform-backend-test-fixtures.md)。本页前面的失败结果保留为修复前基线。
