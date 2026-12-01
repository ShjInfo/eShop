# 后端测试前置条件修复与独立数据库入口

2026-11-21，在主仓库 `D:\netmaui\eShop` 实施。对应[改前基线对照](governance-backend-baseline.md)，本轮仅修改测试与测试运行脚本，不放宽业务校验。

## 修正的 7 项测试

| 测试 | 修正 |
| --- | --- |
| `HostedSupplierRoutesRequireOwnerForListsAndPrivateDocuments` | 已启用库存的店铺创建商品时提供唯一 `ProductKey`；供货商、条码、私有资料及越权断言保持。 |
| `CommonPackageIsCachedPublicAndOnlyShopConfigurationRotatesCredentials` | 假安装包补齐 `postgres/bin/pg_restore.exe`；保留缓存、公开资产、凭据轮换及私有文件排除断言。 |
| `SelfHostedExternalRouteIsArchivedButPlatformAlwaysUsesInternalRoute` | 第二家店使用另一名真实测试店主；保持外部路由归档与平台内部路由验证。 |
| `CurrencyConfigurationPersistsInheritsPlatformAndEnforcesOwnership` | 两店使用不同客户，登录测试身份仍对应第一家店，保持跨店拒绝与币种继承断言。 |
| `EndpointFiltersRanksCapsAndCachesPerShop` | 每次创建验收店铺都建立独立店主，保留筛选、排序、上限、缓存和停用店铺断言。 |
| `RealHostedSharesSeparateShopsAndRejectUnpublishedBundleParts` | 两家真实分享店分别创建店主，保留同商品 ID 的跨店隔离、组合下架部件及图片访问断言。 |
| `EnabledCheckoutWithoutDefaultWarehouseFailsWithoutCreatingOrder` | 先正常加购；在本测试专用数据库里设置订单插入触发器，在结算重新验证库存后、预留库存前取消默认仓库，触达原本要测的 503 分支。保留订单／预留为 0、购物车保留断言，新增默认仓库配置也随事务回滚的断言。 |

最后一项不能只调整“先加购、再取消仓库”的顺序：结算还会重新读购物车，正确的前置校验会先返回 409。首轮定向复验因此为 7 通过、1 失败；进一步明确故障时点后，库存项单独复验通过。触发器只建立在该用例唯一命名的临时数据库中，不进入应用 Schema 或营业库。

## 独立数据库运行入口

`deploy/test-platform-backend.ps1` 默认运行整个 `tests/PlatformAdmin.UnitTests/PlatformAdmin.UnitTests.csproj`，可用 `-Filter` 定向运行。

```powershell
.\deploy\test-platform-backend.ps1
# 定向检查配额并发：
.\deploy\test-platform-backend.ps1 -Filter 'FullyQualifiedName~AppliesQuotaConcurrentlyAndClosesOveragesAtShanghaiMonthEnd'
```

脚本读取已有本机 PostgreSQL 镜像，启动独立容器，仅绑定 `127.0.0.1` 的随机端口；从启动时设置并核验 `max_connections=200`。保留配额测试原有 100 路并发及全部业务断言，不借用或修改正在运行的本机业务 PostgreSQL。临时口令仅在进程环境中传递，不写入命令参数、源码或配置文件。

构建输出与运行日志位于独立的 `artifacts/platform-backend-tests/<RunName>/`。脚本先构建主仓库项目，再执行实际生成的测试 DLL，保存详细文本和 TRX；不附加筛选条件时为完整套件。`finally` 恢复原连接环境变量，核对容器 ID 后删除本次临时容器与临时卷，并记录剩余测试数据库数量。

参数 `-MaxConnections` 可设为 200–500，默认 200；`-PostgresImage` 选择已有本机镜像，镜像 ID 单独留档。不会对业务数据库执行 `ALTER SYSTEM` 或重启本机后端。

## 验证记录

完整 `PlatformAdmin.UnitTests` 套件已运行完毕，**163 项：162 通过、0 失败、1 跳过**，耗时 22 分 30.822 秒，进程退出码 0。已从 TRX 逐一确认上述 7 项及配额并发项均为 Passed。测试与本次 7 个源文件、运行脚本的 SHA256 记录一致。

唯一跳过项为 `PublishedPostgresPackageInstallsRetainsDataAndConnectsThroughProxy`：没有配置外部 Windows PostgreSQL 发布包 `ESHOP_SELFHOST_BUNDLE`，与此前跳过原因相同。不把该项计为通过。构建 0 错误、484 个现有分析器等警告；本轮沿用基线的 `TreatWarningsAsErrors=false`，未处理这些独立警告。

首轮 8 项定向复验为 7 通过、1 失败；随后库存故障时点修正后的专项为 1/1 通过；最后上述完整套件全部可执行项通过。全量运行开始于北京时间 2026-11-21 20:51:08，21:13:44 返回退出码 0；21:13:45 核对剩余测试数据库为 0，21:13:47 删除临时容器和临时卷。本机业务后端与 Windows 进程继续运行，无需重启。

| 证据 | 链接 |
| --- | --- |
| 完整文本日志 | [full-tests.txt](evidence/platform-backend-test-fixtures/full-tests.txt) |
| TRX 结果 | [full-results.trx](evidence/platform-backend-test-fixtures/full-results.trx) |
| 8 项逐项结果与完整计数 | [results-summary.json](evidence/platform-backend-test-fixtures/results-summary.json) |
| 完整构建输出 | [full-build.txt](evidence/platform-backend-test-fixtures/full-build.txt) |
| 容量验证与清理 | [full-lifecycle.txt](evidence/platform-backend-test-fixtures/full-lifecycle.txt) |
| 实际镜像 ID | [postgres-image.txt](evidence/platform-backend-test-fixtures/postgres-image.txt) |
| 测试源文件及脚本哈希 | [test-input-hashes.json](evidence/platform-backend-test-fixtures/test-input-hashes.json) |
| 首次 8 项试跑 | [first-eight-run.txt](evidence/platform-backend-test-fixtures/first-eight-run.txt)、[清理](evidence/platform-backend-test-fixtures/first-eight-lifecycle.txt) |
| 库存故障时点修正后的专项 | [warehouse-rerun.txt](evidence/platform-backend-test-fixtures/warehouse-rerun.txt)、[清理](evidence/platform-backend-test-fixtures/warehouse-lifecycle.txt) |

日志保留原始输出，含工具生成的空行及尾随空格。代码与文档差异检查通过；测试是在当前主仓库完整工作状态下构建运行，保留此前其他未提交工作，不宣称已在干净检出中独立复验。

本轮没有提交。正式启用、营业库切换和真机安装未执行；地图、品牌等既有改动保留；华为云 443 继续搁置。
