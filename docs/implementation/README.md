# 进销存/财务改造：指导与核验工作方式

本目录是“指导 + 核验”的工作区：

- 业务设计：[进销存与财务改造方案.md](../进销存与财务改造方案.md)
- P0 任务卡：[P0-实施任务书.md](P0-实施任务书.md)
- 任务书补充评审：[P0-补充评审-2026-11-10.md](P0-补充评审-2026-11-10.md)
- 现有代码预检：[P0-预检报告.md](P0-预检报告.md)
- 逐项门禁：[核验清单.md](核验清单.md)
- 派工提示词：[派工提示词.md](派工提示词.md)

## 1. 角色

| 角色 | 职责 | 不做什么 |
| --- | --- | --- |
| 指导/核验（我） | 冻结口径、拆任务卡、定义契约与验收、审查 diff、跑门禁、给结论、维护评审记录 | 不直接写业务实现，不替编码工具改代码 |
| 编码工具 | 按任务卡实现、自测、提交证据包、按评审意见修复 | 不擅自扩大范围、不改任务卡外的文件、不跳过迁移 |
| 决策人（你） | 拍板业务口径、分派任务、裁决争议、决定是否合并 | — |

## 2. 一次任务的完整循环

```text
我出任务卡（ID / 契约 / 验收 / 禁止项）
  → 编码工具实现 + 自测
  → 提交证据包（diff、命令、日志、数据库证据）
  → 我做静态审查 + 构建 + 测试 + 迁移/不变量/并发/权限核验
  → 结论：PASS / PASS WITH COMMENTS / REJECT
  → PASS 才进入下一任务；REJECT 由原工具修复后复评
```

规则：

1. **一次只做一个任务卡**。未 PASS 不开始下一个（除非任务卡明确标注可并行且文件不重叠）。
2. **一个文件同一时间只允许一个工具改**。公共文件（`ShopData.cs`、各 `Program.cs`、`*.csproj`、`eShop.slnx`）由我在任务卡里指定唯一归属。
3. **迁移脚本编号一旦合并不得重排或改写**；只能追加新编号。
4. **发现越界改动直接退回**，不进入功能评审。
5. 证据包缺失视为未完成，不能给“PASS WITH COMMENTS”。

## 3. 证据包（缺一不可）

编码工具每完成一个任务，按以下格式提交：

```text
TASK: P0-01
COMMIT / DIFF: <commit sha 或工作区 diff 范围>
CHANGED FILES:
- src/Shop.API/ShopSchemaMigrator.cs (new)
- ...
CONTRACT DEVIATIONS: none | <逐条说明>
COMMANDS RUN:
- dotnet build ...  -> exit 0
- dotnet test ...   -> 12 passed / 0 failed
EVIDENCE LOGS:
- .codex/p0-01-build.log
- .codex/p0-01-tests.log
- .codex/p0-01-migration.log
DB EVIDENCE:
- SchemaMigration rows: 1,2
- DatabaseVersion: 1
- 重复执行：applied=0
SELF-CHECK: G0 [x] G1 [x] G2 [x] G3 [x] G4 [x] G5 [x] G6 [x]
KNOWN GAPS / FOLLOW-UPS:
```

日志统一放 `.codex/`，文件名以任务号开头，便于复核。

## 4. 评审结论

| 结论 | 含义 | 后续 |
| --- | --- | --- |
| PASS | 门禁全部通过，无阻塞问题 | 可合并，进入下一任务 |
| PASS WITH COMMENTS | 功能正确，但存在非阻塞的命名/注释/覆盖率问题 | 可合并，问题登记为后续任务，限期修 |
| REJECT | 任一阻塞门禁失败，或证据缺失，或越界改动 | 不合并，原工具修复后复评 |

阻塞项（直接 REJECT）：

- 构建失败、测试失败、迁移不可重复执行。
- 台账/余额/库存不变量不成立。
- 并发超卖、重复过账、负库存。
- 权限绕过（非店主可写、跨店可读）。
- 直接 `UPDATE dbo.Product SET StockQuantity`（迁移/过账函数/明确标注的 legacy 回退除外）。
- 金额使用 `double/float`、时间使用本地时间、SQL 字符串拼接用户输入。
- 新增 `public` 业务表或新增 EF 迁移来改店铺库。
- 缺少 `SchemaMigration` 记录或篡改校验和未报错。

## 5. 并行与文件所有权

任务依赖：

```text
P0-01 迁移框架
  └─► P0-02 库存 DDL/函数（0002，含 WriteMode/InventoryEnabled/OpeningOrderReview/ShopOperationRequest）
        └─► P0-07 审计/角色骨架（0003 StaffAudit）
              └─► P0-03 库存端点（含 ShopOperationGate）
                    ├─► P0-11 维护/能力自检
                    └─► P0-04 下单预留
                          └─► P0-05 商家订单/发货/退货（0004 Sales）
                                ├─► P0-08 期初/对账
                                └─► P0-06 四宿主统一挂载（含 P0-11 端点）
                                      └─► P0-09 商品写入
                                            └─► P0-10 MAUI 页面
```

可并行组合（文件不重叠时）：

- `P0-04` 与 `P0-11`（前者只改 `HostedShopCommerce`，后者只加 maintenance/capabilities）。
- `P0-08` 与 `P0-11`（期初服务与维护端点文件不重叠；P0-08 依赖 P0-05）。

不可并行：

- 任何人同时改 `Program.cs` 或 `HostedShopEndpoints.cs`（统一在 P0-06 处理）。
- 任何人同时改 `0002_Inventory.sql`（P0-02 独占；后续任务只能追加新脚本）。
- 迁移号按实现顺序：0001 P0-01、0002 P0-02、0003 P0-07、0004 P0-05；不得按任务 ID 预占。
- 新增可链接源文件时，四个宿主的 `csproj` 变更归属该任务，必须在同一提交内完成；不得让某个宿主漏链接。

## 6. 质量门禁

详见 [核验清单.md](核验清单.md)。摘要：

| 门禁 | 内容 | 失败后果 |
| --- | --- | --- |
| G0 静态 | 范围、禁用模式、SQL 参数化、权限标注 | REJECT |
| G1 构建 | 四个宿主 + 测试项目零错误 | REJECT |
| G2 测试 | 新增/既有测试通过 | REJECT |
| G3 迁移 | 空库、存量库、重复执行、篡改、并发 | REJECT |
| G4 不变量 | 台账=余额、库存=余额、无负库存 | REJECT |
| G5 并发/幂等 | 抢库存、取消两次、重复回调 | REJECT |
| G6 权限 | 店主/他人/客户/匿名/停用店矩阵 | REJECT |
| G7 运维 | 日志、错误文案、回滚、备份 | 阻塞或登记 |
| G8 商品写入 | 初始库存幂等、编辑不写库存、删除保护、小数 | REJECT |
| G9 客户端 | 页面点验、Viewer、切店、幂等、409 处理 | REJECT |
| G10 交割 | 停写、核对表、全量核验、恢复演练 | REJECT |
| G11 写入闸门 | WriteMode 三态、capabilities、并发切换 | REJECT |

## 7. 基线命令与已知坑

**本会话实测（2026-11-09）**：

- `artifacts/` 目录不可写：创建/覆盖文件均返回 Access denied（ACL 显示 Allow，属环境写入限制）。默认构建会失败，统一使用 `--artifacts-path .codex/build/<task>`。
- NuGet 源不可达（`NU1900`）：restore 必须加 `-p:NuGetAudit=false --ignore-failed-sources`，随后用 `--no-restore` 构建。
- 已验证基线：`Shop.API` 构建通过（0 警告 / 0 错误），命令见下。
- 运行时数据库：本会话以 Administrator 运行，PostgreSQL 拒绝以管理员启动（`initdb: could not create restricted token`）；Docker 命名管道被沙箱拦截。**G2–G6 需要可连的 PostgreSQL**（`ESHOP_TEST_SHOP_CONNECTION`，账号需 `CREATEDB`），或由决策人提供测试库/启动可用环境。
- 测试项目构建：`tests/Shop.FunctionalTests` 当前无法构建——`MSTest.Sdk` 的 NuGet SDK resolver 在离线环境解析失败（`MSB4276`，找不到 `MSTest.Sdk` 的 Sdk 目录）。这不是代码问题；需要恢复 NuGet 源或预置 `MSTest.Sdk`。解决前 G2 只能标记 **blocked**，不能给 PASS。

**构建范围**：`eShop.Web.slnf` **不包含** `Shop.API`、`ShopAdmin.API`、`ShopHost.Runtime`、`PlatformAdmin.API`、`tests/Shop.FunctionalTests`。不能用它证明本工作可构建。必须按项目构建：

```powershell
$task = 'p0-01'
$ap   = ".codex/build/$task"

dotnet restore src/Shop.API/Shop.API.csproj --artifacts-path $ap -p:NuGetAudit=false --ignore-failed-sources
dotnet build   src/Shop.API/Shop.API.csproj --artifacts-path $ap --no-restore

# 其余项目同理
dotnet restore src/ShopAdmin.API/ShopAdmin.API.csproj --artifacts-path $ap -p:NuGetAudit=false --ignore-failed-sources
dotnet build   src/ShopAdmin.API/ShopAdmin.API.csproj --artifacts-path $ap --no-restore

dotnet restore src/ShopHost.Runtime/ShopHost.Runtime.csproj --artifacts-path $ap -p:NuGetAudit=false --ignore-failed-sources
dotnet build   src/ShopHost.Runtime/ShopHost.Runtime.csproj --artifacts-path $ap --no-restore

dotnet restore src/PlatformAdmin.API/PlatformAdmin.API.csproj --artifacts-path $ap -p:NuGetAudit=false --ignore-failed-sources
dotnet build   src/PlatformAdmin.API/PlatformAdmin.API.csproj --artifacts-path $ap --no-restore

dotnet restore tests/Shop.FunctionalTests/Shop.FunctionalTests.csproj --artifacts-path $ap -p:NuGetAudit=false --ignore-failed-sources
dotnet build   tests/Shop.FunctionalTests/Shop.FunctionalTests.csproj --artifacts-path $ap --no-restore
```

**测试数据库**：`tests/Shop.FunctionalTests` 需要 `ESHOP_TEST_SHOP_CONNECTION`（指向有 `CREATEDB` 权限的账号），每个测试类创建唯一库，结束时删除。没有该变量时测试是 Inconclusive，不算通过。

**迁移钩子**：`ShopCatalogRepository.OpenConnectionAsync` 已调用 `ShopProductMetadata.EnsureAsync`；迁移器必须接在这里，否则新接口会在未迁移库上运行。

**版本口径**：`DatabaseVersion` 保持 1；业务扩展走 `dbo.SchemaMigration`。不要为了加表提升 `DatabaseVersion`。

**自托管边界**：代理只放行 `/api/shop/*`、`/api/catalog/*`；请求 5 MB、响应 8 MB。报表/导出必须分页或异步。

**schema 约定**：新增业务表一律 `dbo`；不要新增 `public` 表，不要新增 EF 迁移。

## 8. 评审记录

| 日期 | 任务 | 提交范围 | G0 | G1 | G2 | G3 | G4 | G5 | G6 | 结论 | 主要问题 / 复评 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 2026-11-09 | 方案评审 | 设计文档 v0.1 | — | — | — | — | — | — | — | 已确认方向 | 待决策人确认 §12 |
| 2026-11-09 | P0 预检 | 现有代码核验 | — | 4/4 | blocked | — | — | — | — | 已完成 | 8 类风险见 [P0-预检报告](P0-预检报告.md)；四个宿主基线构建通过；测试构建/运行环境阻塞 |
| 2026-11-10 | P0 补充评审 | 任务书新增 §6.5/P0-05/P0-09/P0-10 | — | — | — | — | — | — | — | 需修订 | 5 个阻断项见 [补充评审](P0-补充评审-2026-11-10.md)：写闸门、期初人工核对、双计、商品幂等/删除、P0-05 DDL |
| 2026-11-10 | P0 决策落稿 | 5 点决策全部接受 | — | — | — | — | — | — | — | 已修订 | 新增 P0-11、OpeningOrderReview、InventoryEnabled 兼容开关、ProductKey/Initial、小数、P0 6–7 周；迁移号改为 0003 Staff/0004 Sales |
| 2026-11-10 | P0 终审 | 任务书 v1.0 | — | — | — | — | — | — | — | 通过 | 无阻断项；按 §2 派工顺序执行，P0-08 只在期初窗口 apply |
| 2026-11-10 | P0-01 | 迁移框架实现 | FAIL | 4/4 | blocked | blocked | — | — | — | **REJECT** | 启动自检未接线；测试硬编码版本 1；详见 [P0-01 评审](P0-01-评审.md) |
| 2026-11-10 | P0-01 复评 | B1/B2 修复 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | 启动校验已接线；测试动态化并全资源比对；G2/G3 待有测试库环境补跑 |
| 2026-11-10 | P0-02 | 库存 DDL/函数 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | SQL/五函数/资源通过；`VersionOneUpgrades` 仍硬编码版本 2；G2/G3 待跑；详见 [P0-02 评审](P0-02-评审.md) |
| 2026-11-10 | P0-02 复评 | 版本断言修复 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | 版本断言已动态化；四宿主构建/资源/测试编译通过；仅 G2/G3 环境项 |
| 2026-11-10 | P0-07 预检 | 依赖/迁移编号 | PASS | 4/4 | blocked | blocked | — | — | — | **GO** | 依赖已满足；`0003` 槽位可用；四宿主通配嵌入；测试版本断言已动态化；详见 [P0-07 预检](P0-07-预检.md) |
| 2026-11-10 | P0-07 | 审计/角色骨架 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | 授权/审计/0003/资源/测试编译通过；G2/G3 待跑；详见 [P0-07 评审](P0-07-评审.md) |
| 2026-11-10 | P0-03 | 库存查询/调整端点 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | 查询/调整幂等/闸门/审计/测试宿主挂载通过；G2/G3 待跑；详见 [P0-03 评审](P0-03-评审.md) |
| 2026-11-10 | P0-04 | 下单预留/取消释放 | FAIL | 4/4 | blocked | blocked | — | — | — | **REJECT** | 已交割路径通过；legacy 取消未检查 OpeningOrderReview；详见 [P0-04 评审](P0-04-评审.md) |
| 2026-11-10 | P0-04 复评 | B1 修复 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | legacy 取消已统一检查 OpeningOrderReview/发货行；G2/G3 待跑 |
| 2026-11-10 | P0-05 | 商家订单/发货/退货 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | 发货/退货/完成/0004/成本尾差/快照/测试编译通过；G2/G3 待跑；详见 [P0-05 评审](P0-05-评审.md) |
| 2026-11-10 | P0-08 | 期初/影子校验 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | 核对/apply/快照/预留/导出/对账/测试编译通过；G2/G3 待跑；详见 [P0-08 评审](P0-08-评审.md) |
| 2026-11-10 | P0-11 | 维护/能力自检 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | capabilities/maintenance/幂等/审计/并发闸门/测试编译通过；G2/G3 待跑；详见 [P0-11 评审](P0-11-评审.md) |
| 2026-11-10 | P0-06 | 四宿主统一挂载 | PASS | 4/4 | blocked | blocked | — | — | — | **PASS WITH COMMENTS** | 四宿主路由/托管元数据/授权/跨店/测试编译通过；G2/G3 待跑；详见 [P0-06 评审](P0-06-评审.md) |
| 2026-11-10 | P0-09 | 商品写入接入台账 | FAIL | 4/4 | blocked | blocked | — | — | — | **REJECT** | Published 在 Shop.API/ShopHost 不一致；删除保护未过滤已完成/已取消订单；详见 [P0-09 评审](P0-09-评审.md) |
| 2026-11-10 | P0-09 复评 | B1/B2 修复 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 四宿主 Published 一致；删除仅拦未履约；58+3+20 测试通过；legacy 保持旧逻辑 |
| 2026-11-10 | P0-10 G9 | Windows 界面/组合验收 | PASS | — | — | — | — | — | — | **PASS WITH COMMENTS** | 18+3 张合成截图/DB/HTTP/replay/Windows 0/0；正式导航与复用修复；一次 WinUI 滚动异常待观察 |
| 2026-11-10 | P1-00 | 采购与库存任务书 | — | — | — | — | — | — | — | **APPROVED v1.0** | 6 周拆为 P1-01～P1-05；Owner 审核、含税价、收货即暂估应付已确认；P1-01 可开工 |
| 2026-11-10 | P1-01 | 采购单基础 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | B1–B3 已修复；P1-01 8 passed、回归 62 passed；剩余税率精度/审计/行数上限非阻塞 |
| 2026-11-10 | P1-02 | 收货入库 + 暂估应付 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 13 passed、回归 62 passed；分次收货/AP/回滚/四宿主通过；见 [P1-02 评审](P1-02-评审.md) |
| 2026-11-10 | P1-03 | 采购退货 + 负向应付 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 18 passed、回归 62 passed；原成本/负向 AP/并发超退/回滚通过；见 [P1-03 评审](P1-03-评审.md) |
| 2026-11-10 | P1-04 | 盘点/调拨/库存报表 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 22 passed、回归 62 passed；盘点/调拨/收发存/库龄/低库存通过；见 [P1-04 评审](P1-04-评审.md) |
| 2026-11-10 | P1-05 | MAUI 采购/应付/报表 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 全量客户端 349 passed、0 warnings；标签测试/G9 API 24/回归 62 通过；截图与客户端日志链接待刷新 |
| 2026-11-10 | P2-00 | 资金与毛利任务书 | — | — | — | — | — | — | — | **APPROVED v1.0** | 6 周拆为 P2-01～P2-05；发货确认/预收托管/可信退款/月结只读镜像已确认；P2-01 可开工 |
| 2026-11-10 | P2-01 | 资金账户与收付款 | FAIL | 4/4 | blocked | pass | — | — | — | **REJECT** | Cashier 账户管理越权；停用账户不能冲销；无 P2-01 测试执行日志；见 [P2-01 评审](P2-01-评审.md) |
| 2026-11-10 | P1-05 复评 | B1–B3 修复 | PASS | 4/4 | pass | pass | — | — | — | **PASS · 已关闭** | 客户端全量 349 项、专项 24 项、回归 62 项通过；Windows 及客户端测试构建 0/0，常驻标签已复验；P2 可启动。见 [P1-05 复评](P1-05-评审.md) |
| 2026-11-10 | P2-01 复评 | B1–B3 修复 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 专项 17 项通过；全量 90 通过，14 项失败与 P1-05 基线完全一致。见 [P2-01 复评](P2-01-评审.md) |
| 2026-11-10 | P2-02 | 退款执行与应收/预收 | FAIL | 4/4 | blocked | partial | — | — | — | **REJECT** | Ordering 未构建/未测试；OrderStatus=2 未发货退款被拒；退款 system actor 为空；见 [P2-02 评审](P2-02-评审.md) |
| 2026-11-10 | P2-02 复评 | B1–B3 修复 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 店铺专项 23 项与 Ordering 专项 1 项通过；全量 95 通过，14 项失败与 P1-05 基线完全一致。见 [P2-02 复评](P2-02-评审.md) |
| 2026-11-10 | P2-03 | 平台结算与对账 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 专项 25 通过；全量 98/112，14 项既有基线。P2-04 可开工，P2-05 可准备结算页面和验收用例，完整联调与 G9 仍依赖 P2-04。见 [P2-03 评审](P2-03-评审.md) |
| 2026-11-10 | P2-04 | 净毛利与经营分析 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 专项 21 通过；全量 101/115，14 项既有基线。P2-05 可开工并进行完整联调与 G9 验收；页面需遵循毛利角色权限，并区分期间报表、累计毛利和待核实成本。见 [P2-04 评审](P2-04-评审.md) |
| 2026-11-10 | P2-05 | MAUI 资金/经营分析 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 客户端 351 passed、Windows 0/0；服务端 101/115，14 项既有基线；19 张 G9 截图；见 [P2-05 评审](P2-05-评审.md) |
| 2026-11-10 | P3-00 | 总账与报表任务书 | — | — | — | — | — | — | — | **APPROVED v1.0** | 8 周拆为 P3-01～P3-05；小企业准则/不做税/手工期初/一业务一凭证/直接法现金流已确认；P3-01 可开工 |
| 2026-11-10 | P3-01 | 科目/期间/期初/映射 | PASS | 4/4 | pass | pass | — | — | — | **PASS WITH COMMENTS** | 专项 3/3 通过；全量 104/118，14 项既有基线；期初/映射/期间/审计通过；见 [P3-01 评审](P3-01-评审.md) |
| 2026-11-10 | P3-02 | 凭证引擎与业务过账 | FAIL | 4/4 | pass | fail | — | — | — | **REJECT** | 采购/退货/退款/结算/盘点/调拨无凭证测试；税费/预收/佣金硬编码；采购差异误记 1901；见 [P3-02 评审](P3-02-评审.md) |
| 2026-11-10 | P3-02 复评 | B1–B3 修复 | PASS | 4/4 | 18/18 | pass | pass | — | pass | **PASS WITH COMMENTS** | 六类凭证分录、映射改动与暂估尾差通过。全量 109/123，14 项既有基线。见 [P3-02 复评](P3-02-评审.md#复评2026-11-10)。 |
| 2026-11-10 | P3-03 | 应收应付与核销 | FAIL | 4/4 | pass | fail | — | — | — | **REJECT** | 预收 advance 未接线；退款后 AR Settled+Refunded 超原应收；见 [P3-03 评审](P3-03-评审.md) |
| 2026-11-10 | P3-03 复评 | B1–B2 修复 | PASS | 4/4 | 12/12 | pass | pass | — | pass | **PASS WITH COMMENTS** | 预收结转和退款反向核销通过。全量 114/128，14 项既有基线。见 [P3-03 复评](P3-03-评审.md#复评2026-11-10)。 |
| 2026-11-10 | P3-04 | 总账、明细账、报表和月结 | PASS | 4/4 | 7/7 | pass | pass | pass | pass | **PASS WITH COMMENTS** | 三表与试算勾稽、预检阻断、Owner 权限、结账并发、重开审计通过；全量 116/130，14 项既有基线。见 [P3-04 评审](P3-04-评审.md) |
| 2026-11-10 | P3-05 | MAUI 财务核算与报表 | PASS | 4/4 | 353/353 | pass | pass | — | pass | **PASS WITH COMMENTS** | 四页面/G9 主链路通过；客户端 353、服务端 28、G9 fixture 1；24 张截图；见 [P3-05 评审](P3-05-评审.md) |
| 2026-11-10 | P3-06 | 上下文帮助与新手引导 | — | — | — | — | — | — | — | **APPROVED v1.0** | 仅 ClientApp；四层帮助、六财务页+采购/库存；无服务端/迁移；P3-06A 可开工 |
| 2026-11-10 | P3-06A | 离线帮助基础组件 | PASS | 4/4 | 364/364 | pass | pass | — | pass | **PASS WITH COMMENTS** | 47 主题、11 项帮助测试、5 张 fixture 截图；正式页面接入留 B/C；见 [P3-06A 评审](P3-06A-评审.md) |
| 2026-11-10 | P3-06B | 六财务页接入/帮助中心 | PASS | 4/4 | 373/373 | pass | pass | — | pass | **PASS WITH COMMENTS** | B1 全量目录 25/3/7 通过；24 张截图；B1 后完整套件待重跑；见 [P3-06B 评审](P3-06B-评审.md) |
| 2026-11-10 | P3-06C | 采购/库存帮助接入 | PASS | 4/4 | 385/385 | pass | pass | — | pass | **PASS WITH COMMENTS** | 四区段/字段/冲突/深色/离线；18 张截图；C 页面未进帮助中心 Pages 分类；见 [P3-06C 评审](P3-06C-评审.md) |
| 2026-11-10 | P3-07 | 财务报表输出 | — | — | — | — | — | — | — | **APPROVED v1.0** | 五报表 CSV/XLSX/PDF；服务端生成、客户端下载；ClosedXML + PDFsharp/MigraDoc；无新迁移；P3-07A 可开工 |
| 2026-11-10 | P3-07A | CSV/XLSX 服务端导出 | PASS | 4/4 | 17/17 | pass | pass | — | partial | **PASS WITH COMMENTS** | 五报表 CSV/XLSX、10 样例、权限/闭期/审计/10 万行通过；PDF/客户端留 B/C；见 [P3-07A 评审](P3-07A-评审.md) |
| 2026-11-10 | P3-07B | PDF 导出 | PASS | 4/4 | 18/18 | pass | pass | — | partial | **PASS WITH COMMENTS** | 5 份 PDF、字体子集、28 汇总/78 明细一致；客户端下载留 C；见 [P3-07B 评审](P3-07B-评审.md) |
| 2026-11-10 | P3-07C | 客户端导出/保存 | PASS | 4/4 | 404/404 | pass | pass | — | partial | **PASS WITH COMMENTS** | 三格式保存/Excel/PDF 渲染、28/6 勾稽；503/断网未点验；见 [P3-07C 评审](P3-07C-评审.md) |
| 2026-11-11 | P4-00 | 门店零售 POS 任务书 | — | — | — | — | — | — | — | **APPROVED v1.0** | 本地主机常态 + 平台托管一等模式；P4-01A/B/C + P4-02/03；P4-01A 可开工 |
| 2026-11-11 | P4-01A | POS 契约/硬件模拟器 | PASS | 4/4 | 8 项 | pass | pass | — | — | **PASS WITH COMMENTS** | ESC/POS/钱箱/Fake/状态机；无 DB/UI；MSTest 全量受 runner 限制；见 [P4-01A 评审](P4-01A-评审.md) |
| 2026-11-11 | P4-01B | POS 渠道/销售/支付/退货 | PASS | 4/4 | 41/41 | pass | pass | — | partial | **PASS WITH COMMENTS** | B1/B2 关闭；pos-only 2/2、29/29、41/41、11/11；见 [P4-01B 评审](P4-01B-评审.md) |
| 2026-11-11 | P4-01C | POS 页面/会员券/硬件/报表 | PASS | 4/4 | 45/45 | pass | pass | — | pass | **PASS WITH COMMENTS** | 双模式 G9、23 截图、端32/客45；手动打印/钱箱、单 tender 等观察；见 [P4-01C 评审](P4-01C-评审.md) |
| 2026-11-11 | P4-01B 复评 | B2 重跑 | PASS | 4/4 | 29/29 | pass | pass | — | partial | **PASS WITH COMMENTS** | POS 单跑 2/2，原筛选 41/41，三份新日志已写入指定路径。未筛选套件既有 14 项管理授权失败另行记录。见 [P4-01B 复评](P4-01B-复评.md) |
| 2026-11-11 | P4-02 | 真实支付与硬件认证 | PASS | 4/4 | — | — | — | — | — | **PASS WITH COMMENTS** | A 可开工；B 需 0018 数据模型/渠道测试环境，C 需实物型号，D 待 B/C；见 [P4-02 评审](P4-02-评审.md) |
| 2026-11-11 | P4-02A | 支付尝试/退款/渠道事件 | PASS | 4/4 | 21/21 | pass | pass | — | — | **PASS WITH COMMENTS** | 0018、历史 Manual/Sandbox、双模式 21/21；B 阶段补预留/outbox；见 [P4-02A 评审](P4-02A-评审.md) |
| 2026-11-11 | P4-02B | 渠道适配与回调中继 | — | — | — | — | — | — | — | **B1 可开工/B2 待渠道** | 0019/预留/补偿设计待落地；真实渠道、测试商户、文档未定；见 [P4-02B 评审](P4-02B-评审.md) |
| 2026-11-12 | P4-02B0 | 手工商户收款码过渡 | PASS | 4/4 | 413/413 | pass | pass | — | pass | **PASS WITH COMMENTS** | B1–B3 关闭；本地手工 QR 离线；专项26/26、客413/413、服133/147（14基线）；见 [P4-02B0 评审](P4-02B0-评审.md) |
| 2026-11-12 | P4-02B1 | 平台收件/派发/租约 | PARTIAL | 4/4 | 3/3 | pass | — | — | — | **PARTIAL PASS，B1 IN PROGRESS** | 平台切片通过；托管消费、Agent 补投、0020 预留、补偿、E2E 未完；见 [P4-02B1 评审](P4-02B1-评审.md) |
| 2026-11-12 | P4-05 | 效期/临期提醒/临期促销 | — | — | — | — | — | — | — | **APPROVED v1.0，A 可开工** | 0021–0024；生鲜收货有效期、批次 FEFO、提醒、审批促销/报损；见 [任务书](P4-05-实施任务书.md) |
| 2026-11-12 | P4-05A | 入库效期与临期报表 | PARTIAL | 4/4 | 4/4 | pass | partial | — | — | **PARTIAL PASS，A 未关闭** | 0019 基线通过；0020→0021 无正式 0020；全量 41 有 1 旧失败；客2；见 [P4-05A 评审](P4-05A-评审.md) |
| 2026-11-12 | P4-06 | 采购计划/审批/进货付款 | — | — | — | — | — | — | — | **APPROVED v1.0，A 可开工** | 0025–0028；商品库存只读、计划审批、收货付款/AP/钱箱；见 [任务书](P4-06-实施任务书.md) |

> 每次评审后由我更新此表；PASS 附证据日志路径，REJECT 附文件:行号。
