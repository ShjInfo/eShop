# 街商汇（eShop）架构与环境分层评审材料

> 文档编号：WK-20261208-01  
> 版本：1.9（同业评审稿，含首轮意见、数据层专题、P0/P1 进展与登记对齐）  
> 快照：2026-12-08 01:15（北京时间）· HEAD `30c2064e` · 工作区 20 项修改 / 9 项未跟踪  
> 专题补充：2026-12-08 01:52（数据库函数/触发器核对）  
> 评审对象：`D:\netmaui\eShop`，Windows 单机试水部署（5–15 人规模）  
> 材料性质：只读分析，不含业务代码变更；文中路径均相对仓库根目录  
> 适用读者：同业架构、运维、测试评审人

## 1 评审说明

### 1.1 目的

本文把仓库现状、环境分层、发布与测试门禁整理成一份可独立阅读的评审材料，请同业判断三件事：

1. 诊断是否成立，是否有被忽略的事实；
2. 改进顺序是否合理，是否存在更低成本的替代路径；
3. P0 的范围是否足以支撑“对外生产”，哪些必须前置、哪些可以延后。

### 1.2 范围

- 工程构成与依赖关系；
- 开发、测试、预发布、生产四类环境的实际形态；
- 构建、发布、回滚、备份、告警；
- 测试资产与质量门禁；
- 与上述直接相关的配置、凭据和数据隔离。

不在本文范围：业务规则正确性、会计口径、支付渠道合规、性能容量实测、安全渗透测试。

### 1.3 方法

- 静态核对：解决方案、项目文件、启动脚本、Compose、工作流、测试工程；
- 计数：工程数、共享文件数、测试方法数、依赖链接数；
- 只读运行探测：本机 HTTP GET、计划任务状态、备份目录、巡检日志；
- 对照工作登记：`docs/development/work-status.md` 与 `work-log.md`。

### 1.4 快照与限制

| 项 | 说明 |
| --- | --- |
| 代码快照 | HEAD `30c2064e`；工作区含 20 项修改、9 项未跟踪，结论对应工作区而非某个 tag |
| 运行快照 | 生产 release `prod-2026.12.06`（commit `15af00da`）；预发布 VM `172.25.66.160` |
| 只读约束 | 未写入生产库、未改任何业务数据；运行探测均为 GET |
| 现场观察 | 2026-12-08 00:10–01:10，身份服务 `/health` 返回 200，但 `/Account/Login` 与 OIDC discovery 多次 10–60 秒无响应；未做根因定位，本文只把它作为“健康探针不覆盖真实链路”的证据 |
| 计数口径 | 测试方法为静态特性计数，`DataRow` 会展开为更多用例；工程文件数不含 `bin/obj` |
| 未核实项 | `ESHOP_ALERT_WEBHOOK` 是否配置在计划任务环境，未能确认，文中标“待核” |

### 1.5 易误判事实的边界

早期材料中有五处断言过时或过强，本文已修正，评审时请以本表为准：

| 易误判点 | 准确表述 |
| --- | --- |
| `src/ContactDiscovery.Runtime` 是空目录 | 不是。顶层有 `build.cjs`、`client.js`、`package.json` 等 7 个文件与 `node_modules`，是未归位的 Node 工程；`Identity.API/ContactDiscoveryRuntime/server.cjs` 才是生成副本 |
| 四套环境其实都是本地开发 | 过强。预发布已是独立 Hyper-V VM + Compose，生产已切 release 副本；准确说法是“生产与开发同机同卷、生产仍跑 Development，预发布两 lane 也仍是 Development，CI 测试尚未独立成环境” |
| WK-27 的 identity 延迟问题仍待修 | 已修。WK-27 解决的是每请求约 4 秒的 `Identity:Url` 回落；本文现场观察到的登录页 10–60 秒无响应是另一条路径，不能合并 |
| 告警 webhook 未配置 | 脚本已支持。`deploy/health-watch.ps1` 有 `ESHOP_ALERT_WEBHOOK` 调用；当前进程未见该变量，部署任务是否配置待核 |
| 备份不可恢复 | 已改善。UTF-16 问题已修，WK-31 完成同宿主还原演练；剩余风险是 RPO≈24 小时、备份同机、无 PITR，以及 12-06 已发生的约 18.8 小时数据丢失 |

## 2 执行摘要

### 2.1 总体判断

**业务能力完整，工程分层与环境分层滞后于业务。** 当前形态更接近“能跑的单机演示架”，而不是“可对外运营的生产系统”。

合理的是演进方向：单仓、单机、进程级隔离、按工作项留验收证据，足够支撑试水阶段。不合理的是把开发编排当生产运行时：生产跟着开发机走，环境名、发布产物、数据隔离和门禁都没有形成真正的边界。

### 2.2 五个关键发现

| 级别 | 发现 | 一句话证据 |
| --- | --- | --- |
| P0 | 生产以 `Development` 运行，开发端点与固定口令随环境暴露 | `deploy/start-platform.ps1` 硬编码 Development；匿名 `reset-users`；`identity-integration` ROPC 固定密钥；种子账号固定口令 |
| P0 | 生产是单机 + Docker Desktop，开发与生产共用同一 Postgres 卷和端口 | 生产 release 未设 `Postgres:DataVolume`，默认卷 `eshop-postgres-data`；Docker 需管理员登录启动 |
| P0 | 发布不是不可变产物，无自动回滚，版本清单已失真 | 每次启动先 `dotnet build`；`/version.json` 记录 `D916…`，实际 AppHost DLL 为 `55F3…`，且只覆盖编排器 |
| P1 | 43 个工程被文件链接拼成一个编译期单体 | `PlatformAdmin.API` 链接 Shop.API 60+ 个实现文件；`Directory.Build.targets` 再注入 3 个宿主；`src/Shared` 64 个 `.cs` 无 csproj |
| P1 | 测试资产多，但 PR 门禁不覆盖核心服务端，核心业务靠人工 | PR 双工作流只覆盖上游样例（Web.slnf）与客户端（MAUI）；PlatformAdmin、Shop、Identity、PlatformGateway 等服务端测试不参与；`-Full` 仍有 4 项失败 |

### 2.3 建议的三项优先动作

1. **先解耦“开发便利”和“环境名”，再切 Production**：加默认关闭的显式开关，关闭 `reset-users`、ROPC 客户端、默认口令种子和开发证书回退。
2. **发布改为不可变产物 + 字节保真**：CI 产出 publish 包/镜像并记录 digest；`src/Shared/ShopSchema/*.sql` 用 `.gitattributes` 钉住换行字节，发布用 `git archive` 导出。
3. **数据先同机拆卷，再谈独立主机**：生产与开发各用独立 Postgres 实例/卷；生产容器禁用 Docker Resource Saver；备份离机并设 RPO 目标。

## 3 系统与工程构成

### 3.1 业务与部署单元

系统是从 .NET eShop 样例扩展而来的多端平台：平台站、店铺工作台、移动端、平台财务、POS、自托管店铺。生产以 Aspire AppHost 编排十余个 .NET 进程与 Postgres/Redis/RabbitMQ 容器。

| 类别 | 工程 | 观察 |
| --- | --- | --- |
| 编排 | `eShop.AppHost`、`Admin.AppHost` | 前者同时承担开发入口与生产入口 |
| 平台/店铺 | `PlatformAdmin.API`（231 文件）、`Shop.API`（129）、`ShopAdmin.API`（1 个 `Program.cs`） | 三个“服务”共用同一批源码 |
| 身份/网关 | `Identity.API`（177）、`PlatformGateway`（2） | 网关只有 3 个测试 |
| 上游样例 | Basket、Catalog、Ordering + Domain/Infra、OrderProcessor、PaymentProcessor、Webhooks、EventBus | 仍作为独立进程运行 |
| 前端 | WebApp（284）、WebAppComponents、ClientApp（671）、HybridApp、Amap.Maui | MAUI 端文件数最多 |
| 自托管 | ShopHost.Agent/Runtime、Shop.Backups | 与 PlatformAdmin 交叉链接 |

解决方案内工程 43 个：源码 28 个、测试 15 个（不含未入解决方案的 `Identity.AdminReset` 与 `Shop.RepairBrowserHost`）。服务端门禁 `eShop.Server.slnf` 覆盖 39 个；上游 `eShop.Web.slnf` 仍是 26 个样例工程的范围。

### 3.2 工程图谱

![图 2 工程构成：43 个工程，靠“文件链接”拼成一个编译期单体](WK-20261208-01/02-dependency.png)

### 3.3 判断：编译期单体，而不是服务化

`PlatformAdmin.API.csproj` 直接 `<Compile Include="../Shop.API/Operations/*.cs">` 链接了 60 多个 Shop.API 实现文件，还嵌入 WebApp 演示图、OCR 训练数据和 SQL schema；`Directory.Build.targets` 又按工程名把同一批 `Shop.API` 文件注入 `ShopAdmin.API`、`PlatformAdmin.API`、`ShopHost.Runtime`。

这意味着：

- 四个工程共享同一份实现与同一套内部类型，改一个文件四个“服务”一起重编译；
- `ShopAdmin.API` 事实上只是换了宿主壳，不是独立服务；
- 生产上的“多进程”只解决了运行时隔离，没有解决发布与版本边界。

对当前单团队、单机部署，这种结构降低了拆包成本；对“按服务独立发版、独立回滚”的目标，它是不成立的。把它称为“分布式单体”或“编译期单体”比“微服务”更准确。

### 3.4 判断：共享源码不等于共享契约

`src/Shared` 是一个没有 csproj 的目录，64 个 `.cs` 按文件逐个链接进各工程：

| 工程 | 链接 Shared 文件数 |
| --- | --- |
| ClientApp | 53 |
| WebApp | 45 |
| PlatformAdmin.API | 60+ |
| ShopAdmin.API | 25 |
| ShopHost.Runtime | 23 |

目录里混着三类内容，生命周期完全不同：

- **纯契约**：`ShopSalesContracts`、`PlatformFundsContracts` 等，客户端与服务端都该有；
- **展示逻辑**：`StreetCalendarPresentation`（约 18.7KB）、`ProductDisplay`，只该进客户端/Web；
- **服务端实现**：`ShopSchemaMigrator`、`PaymentWebhookSignature`，不应暴露给客户端编译面。

因此建议拆成 `Contracts` / `Presentation` / `Server` 三个类库；只建一个 `Shared.Contracts` 会把迁移器和支付签名继续暴露给客户端。依赖方向检查可以先做一个轻量脚本：`ClientApp` 不得链接 `Server` 类文件，先卡住新增违规。

### 3.5 工程卫生

- `src/Identity.AdminReset` 不在任何解决方案中；
- `tests/Shop.RepairBrowserHost` 是宿主工程却放在 `tests/`；
- `src/ContactDiscovery.Runtime` 是未归位的 Node 工程；
- 根目录有 `0`、`artifacts-wk14/` 等未跟踪残留，以及 `卡券结算模型_v1..v8.xlsx`、多版 PDF/DOCX 等办公文件；
- `docs/deployment` 下约 481 张验收图入库，`.git` 已约 457MB；
- `tmp/` 下评审截图用的浏览器配置目录（如 `tmp/arch-review/edge-profile`）含 `Login Data` 等凭据数据库，属敏感残留：清理须用户单独确认，不得随普通临时文件一并删除（图 4「清敏感临时目录」一格以此为准）。

这些不影响运行，但会降低评审、检索与新成员上手效率，也会让“当前事实”被旧文档淹没（例如 `docs/deployment/status.md` 仍写 HTTP-01 续期，而部署手册已改 DNS-01）。

## 4 运行环境与发布

### 4.1 现状拓扑

![图 1 现状运行拓扑：开发机单点 + frp 隧道，生产以 Development 运行](WK-20261208-01/01-current.png)

请求路径：公网 → 华为云 Nginx（443，三个域名）→ frps → 开发机 frpc → Aspire AppHost。Postgres、Redis、RabbitMQ 由 AppHost 拉起为 Docker 容器。

### 4.2 环境矩阵

| 维度 | 本地开发 | CI / 测试 | 预发布 | 生产 |
| --- | --- | --- | --- | --- |
| 代码来源 | 工作区（含未提交） | PR commit | release tag | release 副本 `prod-2026.12.06` |
| 环境名 | Development | 未统一（部分 Testing） | Development（两 lane） | Development |
| 计算 | 本机 AppHost | 本机/测试宿主 | Hyper-V VM + Compose | 开发机 AppHost |
| 数据 | 本机 Docker 卷 | `ESHOP_TEST_*` 隔离库，未配则跳过 | 独立库 + seed | 生产库，与开发同卷 |
| 证书 | 开发证书 | 无 | 自签 IP 证书 | `devcert.pfx` 空密码 |
| 启动 | 前台 | 手工 `ci-local.ps1` | `docker compose up` | 计划任务 AtStartup + 15 秒重启 |
| 入口 | localhost | 容器网络 | 内网 IP（443/8444） | 公网域名 + frp |
| 告警 | 无 | 无 | 无 | 仅本机日志/事件，外发待核 |

### 4.3 判断：生产即开发机（附边界）

准确地说，不是“四套环境都在本地”，而是：

- **生产与开发同机、同卷、同端口**，生产使用 release 副本，但仍在同一台 Windows、同一套 Docker、同一个默认 Postgres 卷上；
- **预发布已隔离**：独立 Hyper-V VM、独立 Compose、独立卷与自签证书，这是过去一段时间的重要进步（WK-20261204-19/20）；
- **但预发布两条 lane 仍是 Development**，与生产的环境语义一致地“不真实”；
- **CI 测试没有独立环境**，测试直接跑在开发机，依赖本机 Docker 与手工注入的测试库。

同机同卷的直接后果：

1. 开发一旦启动 AppHost，会与生产争同一组端口和同一个卷；
2. 生产容器被 Docker Desktop 暂停时，端口仍在监听，SQL 查询挂起，`/health` 仍返回 200；
3. 生产故障与开发调试共享同一故障域，无法把“开发误操作”与“生产事故”分开定责。

### 4.4 发布链路与不可变产物

生产启动脚本每次先执行 `dotnet build`，再运行 `artifacts/bin/eShop.AppHost/release/eShop.AppHost.dll`；子服务由 Aspire 从源码构建启动。没有“发布包/镜像 → 校验 → 切换”的不可变产物链路，也没有自动回滚。

`/version.json` 记录了 tag、commit、构建时间和 AppHost DLL 的 SHA256；但本次核对发现清单值 `D916…` 与实际 DLL `55F3…` 不一致，且该哈希只覆盖编排器，不覆盖各服务 DLL。版本信息因此只能证明“曾经构建过”，不能证明“当前运行的是哪一版”。

预发布镜像也有可复现性问题：`RELEASE` 由启动参数决定，但 shop/basket/ordering/mockpay 固定为 `rc-android`；release lane 固定 `:20261207` 后又替换过 identity 镜像；`pull_policy: never` 且无 digest。镜像内容与 tag 之间没有强绑定。

### 4.5 数据与备份

- 生产库为单机 Docker 卷 `eshop-postgres-data`，据 WK-31 演练核对为 25 个库；
- 每日 03:00 执行 `pg_dumpall`，`KeepDays=7`，备份目录 `E:\eShop-Data\backups` 与生产同机；
- 无 WAL 归档、无 PITR、无异地副本；
- 12-06 已发生一次约 18.8 小时的数据丢失事故；WK-31 修复了脚本编码问题并完成同宿主临时容器还原演练，但未做异机恢复。

因此，当前能力应表述为“可恢复，但 RPO≈24 小时、RTO 未量化、同机风险未消除”，而不是“备份已完备”。

### 4.6 可观测与告警

健康巡检每 5 分钟检查本机与云端 `/gateway/health`，失败写日志、写 Windows 事件，并可选 POST 到 `ESHOP_ALERT_WEBHOOK`。巡检日志在 00:56 记录过一次 `cloud=502` 并写入 ALERT，说明探针本身在工作；但没有证据表明外发通道已生效。

更关键的是探针覆盖面：`/health` 只证明进程活着。2026-12-08 00:10–01:10 的现场观察中，`/health` 200、未知路由 404 只用 0.5 秒，而 `/Account/Login` 与 OIDC discovery 多次 10–60 秒无响应。按现有巡检标准，这段时间系统是“健康”的，但登录链路实际不可用。

该模式（不碰库的路径快、碰库的路径挂起）与 Resource Saver 暂停容器导致 SQL 挂起的已知现象（图 1）高度吻合，应作为 P0-2 的首查假设：先对生产容器禁用 Resource Saver 再复测登录链路，与 P0-5 联动执行；readiness 查 DB 作为兜底防线，避免两条动作各查各的。

## 5 测试与质量门禁

### 5.1 测试资产

15 个测试工程，静态计数约 1,650 个测试方法（下表括号内均为方法数）；按用例展开后客户端 881 例、PlatformAdmin 315 例、WebApp 191 例。方法数与用例数口径不同，不可直接对比。

| 类型 | 工程 | 主要特征 |
| --- | --- | --- |
| 客户端单元 | ClientApp.UnitTests（731 方法） | POS、个人账本、店铺、目录、身份 |
| 服务端单元/集成 | PlatformAdmin（283）、WebApp（165）、Identity（92）、Ordering（35）、Application（11）、Basket（8）、PlatformGateway（3） | 多数纯逻辑，部分依赖真实 PG |
| 功能/验收 | Shop.Functional（270）、Shop.Backups（11） | 大量用例需浏览器、MockPay、店铺库夹具 |
| Aspire 功能 | Catalog（21）、Ordering.Functional（12）、Basket/Webhooks（各 2） | 启动真实容器，Docker 不可用即失败 |

### 5.2 门禁覆盖

- GitHub PR 有两条工作流：`pr-validation.yml` 只构建并测试 `eShop.Web.slnf`（上游样例范围）；`pr-validation-maui.yml` 在改动触及 `src/ClientApp/**` 时构建客户端并跑 ClientApp.UnitTests——客户端是门禁唯一覆盖到的最大工程。PlatformAdmin、PlatformGateway、ShopAdmin、ShopHost.* 不在 Web.slnf 引用链，Identity、PlatformAdmin、PlatformGateway、Shop.Backups、Shop.Functional 等核心服务端测试两条工作流都不参与 PR。
- 真正的门禁是本机 `deploy/ci-local.ps1`：默认只跑 PlatformAdmin/WebApp/PlatformGateway 三个工程；`-Full` 才跑 14 个，且不包含 ClientApp。
- WK-34 记录 `-Full` 首轮仍有 4 项失败、4 个 Aspire 功能套件启动失败、Shop/Backups 套件未通过；该工作仍为“进行中”。
- 浏览器 e2e 只有上游 3 条（浏览、购物车、结账），账号 `bob`，不覆盖经营、财务、POS、平台后台。

### 5.3 判断：测试多，发布信号弱

测试数量不算少，但“发布前必须绿”的信号没有建立：

- 关键集成测试在未配置测试库时 `Assert.Inconclusive` 跳过，PlatformAdmin 约 222/315 会跳过；“全绿”可能只是“大多没跑”；
- 功能/验收测试依赖人工准备的浏览器、MockPay、店铺库，失败原因常常是夹具而非代码；
- 35 类目 × 三端的业务验收主要靠人工走单和数百张截图，成本高、不可回归；
- 测试库连接串只校验非空，不校验主机/库名前缀；误指生产集群时，测试夹具会对所指集群执行建删临时库等操作（依各夹具实现；虽不改业务库内容，仍是生产集群操作）。

### 5.4 测试库安全

`ci-local.ps1` 把同一个连接串分发给 `ESHOP_TEST_PLATFORM/IDENTITY/SHOP/POS_IDENTITY_CONNECTION`；测试自身有 Inconclusive 守卫，但没有“必须是本机/专用实例”的白名单。只有 `IdentityApiIntegrationTests` 强制了库名前缀。建议把主机与库名前缀校验做进测试夹具，而不是靠人记得。

## 6 诊断结论与优先级

| 编号 | 问题 | 证据 | 影响 | 退出条件 |
| --- | --- | --- | --- | --- |
| P0-1 | 生产运行在 Development | `start-platform.ps1` 硬编码；`Config.cs` 仅 Development 注册 ROPC；`DevelopmentIdentityTestController` 匿名重置；种子账号固定口令；客户端为内存注册（`Program.cs` `AddInMemoryClients`），不持久化 | 开发端点、固定密钥、默认口令、堆栈信息进入公网 | 生产环境名为 Production；开发端点全部由显式开关控制且默认关闭；无默认口令账号；重启后复验 ROPC 客户端不再注册（无存量清理负担） |
| P0-2 | 登录链路阻塞且探针不覆盖 | 00:10–01:10 `/Account/Login` 10–60 秒无响应，`/health` 200；模式与 Resource Saver 暂停容器致 SQL 挂起吻合（首查假设，见 4.6） | 用户无法登录，巡检仍报健康 | 先禁 Resource Saver 并复测登录链路（与 P0-5 联动）；readiness 检查 DB 与发现文档；登录链路冒烟进巡检 |
| P0-3 | 备份 RPO≈24h、同机、无 PITR | 03:00 全量、保留 7 天、E 盘同机；12-06 丢 18.8h | 事故恢复能力不足 | 离机副本 + 30 天保留 + 月度恢复演练；RPO 目标书面化 |
| P0-4 | 发布不可变产物与回滚缺失 | 启动时 build；version 哈希不符；服务端无自动回滚 | 无法证明运行版本，故障回退靠手工 | CI 产物 + digest/哈希校验；N-1 目录与一键切换 |
| P0-5 | 生产与开发同机同卷、Docker 依赖登录 | 默认卷/端口未拆；Docker Desktop 由 HKCU 启动 | 开发误操作可波及生产；重启后无法自愈 | 生产独立实例/卷；禁用 Resource Saver；整机重启复验 |
| P1-1 | 编译期单体 | 60+ 文件链接、`Directory.Build.targets` 注入、Shared 64 文件 | 无法按服务独立发版，回归面放大 | 契约类库 + 依赖方向检查 + 停止新增 Compile Include |
| P1-2 | PR 门禁不覆盖核心 | PR 双工作流仅覆盖 Web.slnf 与 ClientApp（5.2），服务端测试不参与；`-Full` 未绿；e2e 仅上游 | 核心改动可在无信号下合入 | Server.slnf PR 必过；`-Full` 全绿；3 条业务 e2e |
| P1-3 | 配置无分层、凭据散落 | 无 Production appsettings；生产域名硬编码；`start-identity.ps1` 含明文数据库口令 | 环境切换易错，凭据泄露面扩大 | 环境分层配置；密钥外置并轮换；明文凭据移除 |
| P1-4 | 告警与日志未闭环 | 仅本机文件/事件；webhook 待核；无集中日志 | 故障发现依赖人工 | 外部告警通道 + 集中日志 + 关键业务指标 |
| P2-1 | 预发布镜像不可复现 | 固定 `rc-android`、无 digest、两 lane Development | 预发布结论不能代表发布版本 | 按 commit 构建 + digest 固定 + 环境名真实 |
| P2-2 | 仓库与文档卫生 | 游离工程、根目录办公文件、状态文档过期 | 评审与上手成本高，事实易被误读 | 清理清单 + living doc 单一事实源 |

## 7 目标架构原则

### 7.1 五条原则

1. **环境名只表达环境，不表达功能。** 开发便利（测试客户端、重置端点、沙箱支付）一律改成显式开关，默认关闭，生产配置中不出现。
2. **一次构建，逐级晋级。** CI 产出唯一产物并记录 digest；预发布与生产运行同一 digest，生产禁止 build。
3. **配置分层，密钥外置。** 仓库只保留非敏感默认值；环境差异走环境变量/密钥管理；生产域名不写进提交文件。
4. **数据先隔离，再谈高可用。** 生产与开发至少独立实例/卷；备份离机；有明确 RPO/RTO；再考虑 PITR 与异机灾备。
5. **契约用程序集表达，不用文件链接。** 依赖方向可见、可检查；客户端不得编译服务端实现。

### 7.2 目标环境矩阵

![图 3 目标环境分层：一次构建，逐级晋级；生产只发布，不编译](WK-20261208-01/03-target-env.png)

| 维度 | 本地开发 | CI 测试 | 预发布 | 生产 |
| --- | --- | --- | --- | --- |
| 代码 | 工作区 | PR commit | release tag | 同一 tag / digest |
| 环境名 | Development | Testing | Staging | Production |
| 数据 | 本机容器，可重置 | 每轮临时 PG | 固定隔离库 + seed | 生产库 + PITR |
| 产物 | `dotnet run` | 镜像 + digest + 报告 | 同一 digest | 同一 digest，禁止 build |
| 门禁 | 开发者自选 | 构建 + 单测必绿 | 冒烟 + 审批 | 只发布 + 可回滚 |
| 入口 | localhost | 容器网络 | 内网域名 | 公网域名 |

### 7.3 晋级、回滚与配置

- 晋级：PR 合并 → CI 构建 → 测试环境自动部署 → 预发布人工审批 → 生产切换；每一级只提升配置，不重建产物。
- 回滚：保留 N-1 产物与配置快照；切换失败自动回退；回滚后跑同一套冒烟。
- 配置：`appsettings.json` 只放非敏感默认；`appsettings.{Environment}.json` 放环境差异；密钥走环境变量或受控密钥库；启动时打印“环境名 + 产物 digest + 配置来源”，便于审计。
- 副本保真：仓库与运行副本之间单向导出（`git archive`）或设漂移检测，脚本与配置同样适用。WK-31 事故即定时任务跑部署副本、仓库修复未同步所致；只讲配置分层而不治理副本同步，同类事故仍会复发。

### 7.4 数据与可观测目标

- 生产库独立实例/卷；开发默认连不到生产；
- 每日全量 + WAL 归档到离机存储，RPO 目标 ≤15 分钟（或明确接受 24 小时并书面化）；
- 每月一次异机恢复演练，记录 RTO；
- 指标最小集：登录成功率、下单失败率、支付回调失败率、DB 连接池、备份成功率；
- 告警通道：至少一个外部通道（邮件/IM/短信），并做一次“拔掉数据库”演练验证。

## 8 改进路线

### 8.1 阶段路线

![图 4 改进路线：先止血，再立门禁，最后拆结构（已映射既有工作编号）](WK-20261208-01/04-roadmap.png)

### 8.2 P0：本周内

| 动作 | 验收标准 |
| --- | --- |
| 开发端点显式开关（默认关）——已完成（WK-20261208-06）；切 Production 移入 P2 随容器编排落地（用户 2026-12-08 确认） | 开关化已验证：Production 手动运行 `reset-users` 404、ROPC 不注册、默认口令种子不再创建。Aspire 持久容器与既有数据卷密码/端口/锁冲突，干净切换随 P2 容器编排一并解决 |
| 定位登录链路阻塞（首查 Resource Saver），补 readiness——已完成（WK-20261208-04/09） | Resource Saver 已经用户界面关闭（`UseResourceSaver=False` 核实）；readiness 查 DB 与发现文档、登录页 2 秒阈值探测已进巡检并实跑全绿；外部告警 webhook 仍待通道（P1） |
| SQL 字节保真——已完成（WK-20261208-03） | `.gitattributes` 已钉 `src/Shared/ShopSchema/*.sql` 为 `-text`（97 脚本字节零改动）；`deploy/export-release.ps1` 用 `git archive` 导出并逐文件哈希校验；演练 0 漂移 |
| 同机拆卷 + 禁 Resource Saver | 拆卷已完成（WK-20261208-08）：开发默认卷 `eshop-dev-postgres-data`＋独立密钥存储，生产卷 `eshop-postgres-data` 由发布副本/启动脚本显式钉住，开发默认连不到生产；回归测试 21/21。Resource Saver 已界面禁用（用户操作，2026-12-08 核实）；restart 策略＋巡检自愈已完成（WK-20261208-09，见 8.3） |
| 备份离机 + 告警——已完成（WK-20261208-07） | `I:\eShop-Backups` 离机副本 + SHA256 比对 + 14 天清理；巡检增加 26h 新鲜度与副本缺失告警；实跑 544.7MB 两端哈希一致 |
| 发布产物校验——CI 侧已完成（WK-20261208-13），生产切换待 P2 | `release-artifact.yml` 产出 18 工程 publish 包 + 逐文件 SHA256 + 包哈希 + manifest；`verify-release-artifact.ps1` 两级校验；`serviceDllSha256` 覆盖全服务；生产切换/N-1 消费待 P2 |

### 8.3 P1：2–4 周

- 生产容器 restart 策略＋巡检自愈——已完成（WK-20261208-09）：四生产容器 `unless-stopped` 即时生效未中断；巡检对异常退出（退出码非 0）的生产容器自动 `docker start` 并记 `RECOVERED` 日志，人工 stop 不拉回；测试容器实证通过；
- CI 构建镜像/包并记录 digest；预发布两 lane 固定版本——已完成（WK-20261208-13，提交 `a63fac8e`）：Windows 单机生产走 publish 目录＋切换路线，CI 产出 publish tar.gz＋逐文件 SHA256＋包哈希＋manifest（18 工程矩阵，保留 30 天）；`verify-release-artifact.ps1` 两级校验（包哈希→逐文件核对，不符拒绝、不覆盖既有目录）；`release-info.ps1` 增全服务 DLL 哈希 serviceDllSha256（修复清单只覆盖编排器）；预发布 9 应用镜像全 `${RELEASE:?}` 钉住（start.sh/sync-release.py/README 三集合一致由测试固化），镜像 ID 由 VM 侧 sync-release.py 既有机制核验。新增一致性回归 6 项（AppHost 27/27）、Server.slnf Release 0 错误、18 工程本机 publish 演练与 verify 等价演练 4 用例全过。遗留：staging-release lane mockpay:rc-android 为 VM 侧手工构建镜像，归 P2 容器编排落地时收敛；预发布 VM 下次晋级需按九应用重新生成演练包（旧六服务包将被拒绝）；
- `eShop.Server.slnf` 构建 + 单测进 PR 必过——工作流已落地（WK-20261208-10，提交 `b3371c0d`）：PR build Server.slnf＋9 单测项目直跑宿主＋一次性 PG service container（数据库测试真实执行）；新增夜间全量工作流（北京 02:30，单测＋5 个 Aspire 功能测试）。本机等价验证（隔离库 pgtest-wk10）：Server.slnf Release 构建 0 错误；其余 8 个单测项目全绿（416 项：411 过、5 守卫跳过、0 失败）；PlatformAdmin 315 项＝309 过、2 跳过、4 失败——其中 3 项与 WK-34 登记完全一致（Dapper 枚举、团长协商、期初 409），1 项配额并发为全量运行时瞬时连接耗尽（单独重跑通过）。WK-34 三项修复前 PR 门禁 PlatformAdmin 为红，属既有问题非本次引入；`-Full` 全绿仍待办。**后续（WK-20261208-12，提交 `837c6b5f`）**：三项已修复——Dapper 项定性为测试代码传参缺陷（非业务缺陷）；期初 409 与团长协商均为共享隔离库残留状态污染，测试收尾统一清理，业务规则未放宽；修复后全量 315＝313 过/2 守卫跳过/0 失败（本机等价验证），远端门禁转绿待推送后首跑观察；
- 3 条业务 e2e（登录→商汇→下单→MockPay；店主工作台→POS 收款；平台财务凭证）；
- 外部告警通道 + 集中日志；测试库 host/前缀白名单；
- 配置分层：补 `appsettings.Production.json`，移除生产域名硬编码与明文凭据——已完成（WK-20261208-11）：`start-identity.ps1` 明文口令移除（env→密钥存储回退）；AppHost/Gateway/PlatformAdmin 三处 appsettings 生产域名置空，start-platform/health-check 补"参数→env→appsettings→密钥存储"解析链，health-watch 云端探测参数化；AppHost 新增 Production 非敏感骨架；网关"未配置即快速失败"补 4 用例固化。验证：Server.slnf 构建通过、网关 7/7、AppHost 21/21、PlatformAdmin 315 项与 WK-10 基线一致（4 失败均既有登记项，无新增回归）；生产运行副本零触碰。高德 Web 密钥核实从未入库（gitignore），无需轮换；旧库口令 git 历史残留已失效，历史重写需另行授权。脚本实跑受会话执行策略限制，逻辑经语法解析＋内联等价验证，正式实跑待常规终端。客户端发布配置（publish-app 参数默认值、backend.Production.json）属打包必需，不在服务端范围。

### 8.4 P2：1–2 月

- 按 3.4 口径建 `Contracts` / `Presentation` / `Server` 三类库，分步停止 `Compile Include`；抽 `Shop.Core`，明确 4 个部署单元；
- 生产迁出开发机：数据库独立主机，应用容器编排；AppHost 回归本地开发；**生产切 Production 环境名随本项落地**（WK-20261208-06 开关化已就绪；Compose 固定容器/密码/端口，绕开 Aspire 持久容器随机化，用户 2026-12-08 确认）；
- WAL/PITR、OTel 全链路、SLO；
- 35 类走单转脚本回归，人工只做 UI 抽查；
- 数据层治理：现有 31 个函数/31 个触发器建立契约测试与版本清单，新增函数按 9.4 准入。

### 8.5 P3：季度

多店并发压测、真实支付渠道、异机灾备、SBOM/漏洞扫描、发布自动晋级与回滚演练。

### 8.6 四个关键设计决定

1. **开发便利开关化**：先做 `ESHOP_ENABLE_DEV_ENDPOINTS` 一类开关，默认关；不要在切 Production 时同时改行为和环境名，否则功能测试链路会被一起打断。
2. **SQL 字节保真与副本保真**：迁移器按原始字节 SHA256 校验，换行变化即拒绝服务；必须用 `.gitattributes` 钉住，并用 `git archive` 发布，不能靠“文件复制时小心”。脚本与配置同样适用副本保真：仓库修复必须单向同步到运行副本或设漂移检测（WK-31 事故根因）。
3. **同机先拆卷**：不必等独立主机；两个 Postgres 实例/两套卷就能消除“开发误操作打到生产”的最大风险。
4. **Shared 三类拆分**：`Contracts` 可共享，`Presentation` 只进客户端/Web，`Server` 只进服务端；先做依赖方向检查脚本，防止边拆边新增。

## 9 专题：业务逻辑写入数据库的评估

> 背景：评审中提出“把业务逻辑写进数据库、用存储过程表达”。本节核对仓库现状并给出边界建议。结论：**局部可行，全量不建议**。

### 9.1 现状：已经是混合模式

仓库不是“纯应用层”。当前有 **31 个函数名（含触发器函数）、31 个 `CREATE TRIGGER` 定义（含后续迁移重建）、0 个 `CREATE PROCEDURE`、0 个 `SECURITY DEFINER`**；业务逻辑主要位于 C#，但库存、积分、凭证/总账、平台手续费等关键不变式已经下沉到数据库。

| 领域 | 现有数据库逻辑 | 调用/证据 |
| --- | --- | --- |
| 库存 | `dbo.inventory_post`、`inventory_reserve`、`inventory_release`、`inventory_pos_sale`；含幂等键、advisory lock、行锁、数量/成本校验 | `src/Shared/ShopSchema/0002_Inventory.sql`；`ShopInventory.cs` 155 行、`ShopPos.cs` |
| 积分 | `dbo.member_point_post`、`member_point_expire`、`member_point_available` | `ShopPos.cs` 138 行，在 POS 事务内调用 |
| 店铺凭证 | `dbo.voucher_guard`、`voucher_check_balance`、VoucherImmutable/VoucherEntryImmutable 触发器 | `src/Shared/ShopSchema/0014_Vouchers.sql`（店铺库） |
| 平台总账 | 平台凭证不可变与期间守卫触发器（gl_voucher/gl_close_voucher）、`platform_fee_voucher_immutable` | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql`、`PlatformFeeAccounting.Schema.sql`（平台库） |
| 平台手续费 | `platform_finance.post_groupbuy_fees` 用 `INSERT ... SELECT ... ON CONFLICT` 批量幂等入账 | 同上 |
| 迁移 | 97 个 schema 脚本，`LatestVersion = 101`，按原始字节 SHA256 校验 | `src/Shared/ShopSchemaMigrator.cs` 16 行 |

两个技术事实：

- 仓库全部用**函数**而非**过程**。PostgreSQL 函数在调用方事务内执行，C# 传入同一个 `NpgsqlTransaction`；过程可以 `COMMIT`，会破坏“整单要么全成、要么全败”。
- 没有 `SECURITY DEFINER`，函数以调用方权限执行，没有额外提权面。

### 9.2 全量下沉的代价

| 维度 | 变化 | 判断 |
| --- | --- | --- |
| 单库原子性 | 多表写入在一个函数内完成，减少漏步骤 | 改善 |
| 跨库流程 | 平台库与店铺库是两个库，函数无法跨库事务；凭证守卫两边各有一套（9.1）即现成例证 | 无解，仍需应用/Outbox 编排 |
| 发布与回滚 | 函数是 schema 对象，要走每店迁移；当前迁移器只向前、无 down 路径 | 明显恶化 |
| 测试 | PL/pgSQL 分支、锁、并发都要真实 PG；当前 PR 门禁不跑 DB，测试大量 Inconclusive | 恶化 |
| 排错与可观测 | 异常、锁等待、执行计划都在库内；trace/actor 需手工传参 | 恶化 |
| 多租户 | 每个店铺一个库，函数变更要滚动到所有店，长 DDL 锁、版本偏差 | 恶化 |
| 团队与工具 | PL/pgSQL 的可读性、重构、评审、IDE 支持都弱于 C# | 恶化 |
| 安全 | 集中校验是好事；但 `SECURITY DEFINER`、`search_path`、权限授予容易出坑 | 可好可坏 |
| 性能 | 减少 round trip、集合运算更快；但 DB CPU、连接、单机 Postgres 会成为新瓶颈 | 局部改善、整体有风险 |

一句话：它能改善“单库内多表写入的一致性”，但不会改善当前的环境、发布、数据可靠性；这三项才是第 6 节的 P0。

### 9.3 适合与不适合

| 类型 | 建议 | 例子 |
| --- | --- | --- |
| 必须由数据库保证 | 约束、唯一索引、外键、check、append-only、不可变保护、幂等键 | 凭证不可改、库存余额、幂等入账 |
| 适合数据库函数 | 单库、无外部 I/O、高并发、多表原子、契约稳定的写单元 | 库存扣减/预留、POS 销售/退款入账、结算分摊、月结结转 |
| 适合视图/函数 | 集合计算、对账、报表 | 手续费余额、总账试算、账龄 |
| 必须留在应用 | 权限/租户、定价/促销/优惠券规则、订单状态机、售后流程、支付渠道与回调验签、OCR/AI、跨库编排、通知 | 现有 `ShopPostingRules`、促销、支付回调 |
| 慎用触发器 | 审计、`updated_at`、不可变保护可以；业务状态迁移、跨表副作用不要藏进触发器 | 现有不可变触发器是正面例子 |

### 9.4 治理清单（若继续扩大）

1. **准入**：单库、无外部 I/O、需要多表原子或高并发、契约稳定、可幂等；五条缺一不做。
2. **函数优先**：用函数而非过程；函数在调用方事务内执行，过程内 `COMMIT` 会破坏整单原子性。
3. **安全**：默认 `SECURITY INVOKER`；`REVOKE ALL ... FROM PUBLIC`；固定 `search_path`；应用角色最小权限；租户隔离用 RLS 或强制 `shop_id` 参数。
4. **版本化**：函数签名兼容（新增参数带默认值或 `_v2`）；迁移脚本只增不改；保留旧函数与回滚开关。
5. **测试**：pgTAP 或集成测试覆盖分支、并发、幂等、失败回滚；CI 必须有临时 PG，不能靠 `Inconclusive`。
6. **可观测**：入参带 `trace_id` / `actor`；启用 `pg_stat_statements`、慢查询、锁等待；SQLSTATE 映射成稳定错误码。
7. **发布与回滚**：expand → 切应用 → contract；先加函数/视图，再切读路径，最后删旧路径；禁止在函数里做不可逆外部副作用。

### 9.5 如果要做试点

不建议从权限或促销开始。优先选 **POS 销售整单入账**（销售 + 库存 + 资金流水 + 会计凭证）或 **退款入账**：天然多表、强原子、可幂等，且现有 C# 已在同一事务里调用 `inventory_post`、`member_point_post`，增量成本最低。

试点验收：重复请求只入账一次；任一步失败整体回滚；金额/库存/凭证一致；P95 不劣化；回滚 10 分钟内完成；影子运行结果与旧路径一致后再切一家店。

边界：试点不得改变已确认的逐笔入账语义——销售/退款、库存、资金流水和会计凭证仍在同一业务事务内提交、失败整体回滚，交班只做汇总核对与差异留痕（用户 2026-11-24 确认的口径）。下沉只换实现位置，不改入账时机与业务规则。

## 10 风险登记

| 编号 | 风险 | 可能性 | 影响 | 现有缓解 | 建议 |
| --- | --- | --- | --- | --- | --- |
| R1 | 生产 Development 暴露开发端点/默认口令 | 高 | 高 | 仅 `DevelopmentAuthentication__Enabled=false` | P0-1 开关化 + 切 Production |
| R2 | 登录链路阻塞未被发现 | 高 | 高 | `/health` 巡检 | P0-2 readiness + 业务冒烟 |
| R3 | 单机断电/休眠/Docker 停止 | 高 | 高 | 计划任务重启 | P0-5 拆卷/禁暂停；P2 迁出 |
| R4 | 备份同机、RPO 24h | 中 | 高 | 每日 dump、7 天、演练 | P0-3 离机 + PITR |
| R5 | 发布副本漂移/无回滚 | 中 | 高 | 手工核对、release 目录 | P0-4 产物校验 + N-1 + 副本保真 |
| R6 | 编译期耦合导致回归放大 | 高 | 中 | 单仓全量编译 | P2 拆契约/依赖检查 |
| R7 | 核心改动无自动门禁 | 高 | 中 | 人工验收 | P1 Server.slnf + e2e |
| R8 | 告警不闭环 | 中 | 中 | 本机日志/事件 | P1 外部通道 |
| R9 | 明文凭据/开发证书 | 高 | 中 | 仓库外密钥部分 | P0-1 移除 + 轮换 |
| R10 | 文档事实漂移 | 中 | 低 | 工作登记 | P2 living doc 单一事实源 |
| R11 | 数据库逻辑扩散，迁移/回滚耦合 | 中 | 高 | 函数集中在库存/总账；迁移器 SHA256 校验 | 第 9 节准入 + 契约测试 + 版本化 |

## 11 提请同业评审的问题

1. 是否认可“先环境语义、再发布产物、最后拆结构”的顺序？有没有更低成本路径？
2. 在 5–15 人试水阶段，生产迁出开发机的最小边界是什么：只独立数据库，还是必须独立应用主机？
3. 43 个工程、1 个编译单元，拆 `Contracts/Presentation/Server` 是否足够？是否需要内部 NuGet 版本化？
4. 生产与预发布同物理机、不同 VM，风险是否可接受？资源上限和故障域如何划？
5. 在 Windows 单机约束下，发布产物选“publish 目录 + 切换”还是“容器镜像 + digest”？各自代价如何？
6. PR 必跑数据库集成测试的成本如何控制：临时 PG、容器池，还是只跑无 DB 子集 + 夜间全量？
7. RPO 24 小时对试水期是否可接受？PITR 的最小落地方案是什么（WAL 归档到对象存储）？
8. 开发端点开关的边界：哪些必须保留（测试客户端、沙箱支付）、哪些应直接删除？如何防止再次以环境名当功能开关？
9. 可观测最小集（登录成功率、下单失败率、支付回调失败率、DB 池、备份成功率）是否认同？还有必须补的指标吗？
10. 对“生产跑在开发机”的合规、保险与数据责任风险，同业的底线是什么？
11. 业务逻辑下沉的边界：是否同意“数据库管事实与不变式、应用管决策与流程”？现有 31 个函数与 31 个触发器应先补契约测试还是先冻结新增？

### 评审意见回执（供评审人填写）

| 项 | 结论 |
| --- | --- |
| 总体方向 | 同意 / 有条件同意 / 不同意 |
| 诊断是否成立 | 是 / 部分 / 否 |
| P0 范围 | 足够 / 需增 / 需减 |
| 必改项 |  |
| 建议项 |  |
| 其他事实纠正 |  |

## 附录 A 证据索引

| 主题 | 位置 | 证明 |
| --- | --- | --- |
| 生产环境名/证书 | `deploy/start-platform.ps1` 114–122 行 | 硬编码 Development、HTTP、devcert |
| Postgres 默认卷 | `src/eShop.AppHost/AppHost.cs` 56–67 行、`Extensions.cs` `ResolvePostgresDataVolume` | 拆卷后（WK-20261208-08）仓库编排默认开发卷 `eshop-dev-postgres-data`；生产卷 `eshop-postgres-data` 由发布副本/启动脚本显式钉住 |
| Development 专用 ROPC 客户端 | `src/Identity.API/Configuration/Config.cs` 227–236 行 | 固定 `integration-secret`，仅 Development 注册 |
| 匿名重置端点 | `src/Identity.API/Controllers/DevelopmentIdentityTestController.cs` 17–33 行 | 仅 Development，但无鉴权 |
| 默认口令种子 | `src/Identity.API/UsersSeed.cs` 45、200 行 | 缺失时创建 alice/admin，固定 `Pass123$` |
| 迁移器字节校验 | `src/Shared/ShopSchemaMigrator.cs` 106 行 | 对原始字节做 SHA256 |
| SQL 换行未钉住 | `.gitattributes` | 仅 `* text=auto` 与 `*.sh`，无 `*.sql` 规则 |
| 编译期链接 | `src/PlatformAdmin.API/PlatformAdmin.API.csproj` 104–161 行 | 60+ Shop.API 文件链接 |
| 条件注入 | `Directory.Build.targets` 11–30 行 | 向 3 个宿主注入 Shop.API 文件 |
| PR 门禁范围 | `.github/workflows/pr-validation.yml` | 已改 build `eShop.Server.slnf`＋9 单测项目＋隔离 PG（WK-20261208-10；原口径只 build/test `eShop.Web.slnf`） |
| 夜间全量工作流 | `.github/workflows/nightly-full.yml` | 北京 02:30 cron＋手动触发；单测＋5 个 Aspire 功能测试（WK-20261208-10 新增） |
| PR 门禁（客户端） | `.github/workflows/pr-validation-maui.yml` | ClientApp 改动触发构建与 ClientApp.UnitTests |
| 身份客户端内存注册 | `src/Identity.API/Program.cs` 108 行 | `AddInMemoryClients`，切环境名重启即生效，无存量清理 |
| 本地门禁 | `deploy/ci-local.ps1` 19–29、48–66 行 | 默认 3 个工程，`-Full` 14 个 |
| 备份策略 | `deploy/backup-production.ps1` 1–5 行；计划任务 `eShop-DB-Backup` | 保留 7 天、E 盘；每日 03:00 |
| 健康巡检 | `deploy/health-watch.ps1` | `/health`、事件日志、可选 webhook |
| 预发布环境 | `deploy/preprod/compose.yml` 22 行 | 两 lane 均 Development |
| 发布副本事故 | `docs/development/work-status.md` WK-20261207-28 | CRLF 导致迁移校验失败 |
| 备份修复与演练 | 同上 WK-20261207-31 | UTF-8、还原 25 库 |
| 身份 4 秒修复 | 同上 WK-20261207-27 | `Identity__Url` 修复 |
| 门禁首轮 | 同上 WK-20261207-34 | 4 项失败、功能套件待办 |
| 库存函数 | `src/Shared/ShopSchema/0002_Inventory.sql` | `inventory_post` 幂等/锁/校验 |
| 平台手续费函数 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql` | `post_groupbuy_fees` 与不可变触发器 |
| 店铺凭证守卫 | `src/Shared/ShopSchema/0014_Vouchers.sql` | `voucher_guard`、`voucher_check_balance`（店铺库） |
| 平台总账守卫 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql` | gl_voucher/gl_close_voucher 不可变与期间守卫（平台库） |
| 积分事务内调用 | `src/Shop.API/Operations/ShopPos.cs` 138 行 | `member_point_post` 与 POS 同事务 |
| 迁移器版本 | `src/Shared/ShopSchemaMigrator.cs` 16 行 | `LatestVersion = 101` |

## 附录 B 工作编号映射

| 编号 | 主题 | 状态 | 与本材料关系 |
| --- | --- | --- | --- |
| WK-20261206-16 | 持续化开发/测试环境六步 | 执行中，Step 6 部分 | 已落地 release/version/备份/巡检；P1 延续 |
| WK-20261206-12 | 常驻测试环境（Staging）改造 | 任务书待评审 | 预发布独立 VM 的基础；目标矩阵 7.2 |
| WK-20261207-27 | 身份 Bearer 地址修复（4 秒） | 已完成 | 与本文现场登录阻塞区分 |
| WK-20261207-28 | 发布副本 CRLF 修复 | 已完成 | 支撑 P0 SQL 字节保真 |
| WK-20261207-31 | 备份脚本修复与还原演练 | 已完成 | 支撑 P0-3 的现状表述 |
| WK-20261207-34 | 后端门禁 `-Full` | 进行中 | P1 门禁 |
| WK-20261203-21 | 35 类目验收 | 后台通过，前台待验 | P2 转脚本回归 |
| WK-20261203-35 | 支付沙箱 | 待实际渠道 | P3 真实支付 |
| WK-20261201-03 | 自托管 PostgreSQL 发布包 | 待环境 | 不在本文范围 |

## 附录 C 术语

| 术语 | 含义 |
| --- | --- |
| 编译期单体 | 多个进程/工程在编译时共享同一批源码，边界不在服务接口 |
| 不可变产物 | 一次构建后不再修改的发布物，以 digest/哈希标识 |
| RPO / RTO | 可接受的数据丢失窗口 / 恢复所需时间 |
| PITR | 基于 WAL 归档的时间点恢复 |
| readiness | 能接业务流量的健康检查，区别于仅证明进程存活的 liveness |
| 晋级 | 同一产物从测试→预发布→生产逐级部署，不重新构建 |

## 附录 D 变更记录

| 版本 | 日期 | 变更 |
| --- | --- | --- |
| 1.0 | 2026-12-08 | 首版评审稿：四张图、五处事实修正、P0/P1/P2 路线、风险登记与评审问题 |
| 1.1 | 2026-12-08 | 首轮评审意见修订：PR 双工作流事实、测试库风险表述依夹具实现、三类拆分口径统一（8.4）、Resource Saver 根因假设与 P0-2/P0-5 联动、副本保真入 7.3 与设计决定 2、内存客户端事实入 P0-1、R5 编号修正、方法数/用例数口径、敏感临时目录清理约束 |
| 1.2 | 2026-12-08 | 新增第 9 节数据层专题（31 函数/31 触发器核对、全量下沉代价、边界与试点）；风险 R11、评审问题 11、证据索引补 4 行；原第 9/10 节顺延为 10/11 |
| 1.3 | 2026-12-08 | 数据层专题复核修订：9.1 凭证守卫证据归属拆为店铺（0014_Vouchers.sql）与平台（PlatformResponsibilityCenters/PlatformFeeAccounting）两行并作为 9.2 跨库例证；P1-2 证据列对齐双工作流口径；问题 11 计数改为 31 函数＋31 触发器；9.5 补试点不得改变已确认逐笔入账语义的边界；证据索引补 2 行 |
| 1.4 | 2026-12-08 | P0 实施进展同步：开发端点开关化完成并验证（WK-20261208-06）；Production 干净切换因 Aspire 持久容器与既有数据卷冲突受阻，经用户确认移入 P2 随容器编排替代 AppHost 一并落地；8.2/8.4 相应更新 |
| 1.5 | 2026-12-08 | P0 第 6 步同机拆卷完成（WK-20261208-08）：仓库编排默认开发独立卷 `eshop-dev-postgres-data`＋独立 UserSecrets 编号，生产卷 `eshop-postgres-data` 由发布副本/启动脚本显式钉住、数据不迁移；开发口令经 `Postgres:Password` 固定避免随机重置；导出脚本自动恢复生产密钥编号并修复既有无 BOM 解析缺陷；回归测试 21/21；8.2 与证据索引相应更新 |
| 1.6 | 2026-12-08 | P0 收口＋P1 开工：Resource Saver 经用户界面禁用并核实（`UseResourceSaver=False`），8.2 两行标注完成；容器 restart 策略＋巡检自愈完成（WK-20261208-09，unless-stopped 即时生效＋异常退出自动拉回实证）；PR 门禁重写为 Server.slnf＋9 单测＋一次性 PG，新增夜间全量工作流（WK-20261208-10，提交 `b3371c0d`；本机等价验证完成：8 项目全绿，PlatformAdmin 3 项失败与 WK-34 一致＋1 项瞬时连接耗尽单独重跑通过）；8.3 补进展、证据索引更新 PR 门禁行并补夜间工作流行 |
| 1.7 | 2026-12-08 | WK-34 三项测试失败修复完成（WK-20261208-12，提交 `837c6b5f`）：Dapper 项定性更正为测试代码传参缺陷（业务代码无缺陷）；期初 409 与团长协商均为共享隔离库残留状态污染，7 个测试文件收尾清理，业务规则未放宽；修复后 PlatformAdmin 全量 315＝313 过/2 守卫跳过/0 失败（本机等价验证）；8.3 PR 门禁条目补注记 |
| 1.8 | 2026-12-08 | CI 产物 digest 与预发布版本固定完成（WK-20261208-13，提交 `a63fac8e`）：新增 release-artifact 工作流（18 工程矩阵 publish＋逐文件 SHA256＋包哈希＋manifest）与 verify-release-artifact.ps1 两级校验；release-info.ps1 增全服务 DLL 哈希；预发布 9 应用镜像全 RELEASE 钉住、三集合一致由测试固化（新增回归 6 项，AppHost 27/27）；8.3 CI 产物条目标注完成，staging-release lane VM 手工镜像遗留归 P2 |
| 1.9 | 2026-12-08 | 登记对齐：WK-20261208-01 评审行由 1.3 对齐到 1.9（本版）并补 1.4–1.8 提交；磁盘迁移改空号 WK-20261208-14；WK-04/06 状态修正；8.2 SQL 字节、备份离机、发布产物三行补完成标记；无业务代码变更 |

