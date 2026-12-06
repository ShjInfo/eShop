# WK-20261206-16 持续化开发/测试环境六步推进

- 日期：2026-12-06
- 目标：按六步把 release、开发、Staging 分开，先固化生产，再补数据、CI、移动入口和运维
- 状态：Step 1–4 完成；Step 5 进行中；Step 6 待开始

## Step 1 · 冻结 release

- tag：`prod-2026.12.06`
- commit：`15af00da4d8e290e641ecf6699c46eb7602cddd4`
- release worktree：`D:\eShop-Releases\prod-2026.12.06`（detached）
- 不包含：WK-20261206-10/WP3 未提交改动
- release AppHost 已构建通过，`-CheckOnly` 通过

## Step 2 · 外置数据目录

- 店铺存储：`D:\eShop-Data\hosted-shop-storage`（从 `src/PlatformAdmin.API/App_Data` 复制，12 个文件/2.4MB）
- 机器环境变量：`ShopProvisioning__StorageRoot=D:\eShop-Data\hosted-shop-storage`
- 生产数据库备份：`E:\eShop-Data\backups\prod-all-20261206-225802.sql`（528MB）

## Step 3 · 生产切到 release

- `eShop-AppHost` 任务入口改为：
  `D:\eShop-Releases\prod-2026.12.06\deploy\start-platform.ps1`
- 运行进程：
  `D:\eShop-Releases\prod-2026.12.06\artifacts\bin\eShop.AppHost\release\eShop.AppHost.dll`
- 第一次切换因旧 DCP 进程残留失败，已回滚；清理 DCP 后重试成功
- 复验：`deploy/health-check.ps1` 全部通过；云端 `/gateway/health` 200
- 回滚记录：`D:\eShop-Data\release-switch-20261206-*.json`

## Step 4 · 开发/Release 双线

| 线 | 位置 | 用途 |
| --- | --- | --- |
| 开发 | `D:\netmaui\eShop` | WK-10/WP3 等未验收功能 |
| Release | `D:\eShop-Releases\prod-2026.12.06` | 生产，只读，不再改代码 |
| Staging | WK19 VM `172.25.66.160` | 后续只部署 release 候选 |

规则：

- 开发工作区不再直接启动生产；
- release 目录不再改代码；升级=新 release 目录 + 切任务；
- WK-10/WP3 留在开发线，补验收后再做新 release。

## Step 5 · 数据与版本门禁（进行中）

已完成：

- `deploy/preprod/seed-pilot/`：pilot 账号、person、G01 商品、合成 ShopApplication 的 SQL；README 说明执行顺序和“生产必须走审批”
- `deploy/release-info.ps1`：生成 `release.json`
- 当前 release manifest：

```json
{
  "tag": "prod-2026.12.06",
  "commit": "15af00da4d8e290e641ecf6699c46eb7602cddd4",
  "appHostDllSha256": "D916C926F9D9C1CCCB8283E58BAFBB9769FC534E443A7A1DF44BEA0D896D0B27",
  "shopSchemaTarget": 100,
  "storageRoot": "D:\\eShop-Data\\hosted-shop-storage"
}
```

待补：

- 一键 seed/reset 脚本（当前 reset 仍用 VM 检查点）；
- `/version` 端点；
- CI 构建/测试门禁（仓库已有上游 workflow，需要按本项目分支调整）。

## Step 6 · 移动、自启、备份、可观测（待开始）

- 预发布补 mobile-bff/basket/ordering 或建立手机可达测试域名；
- 生产开机自启（服务化/AtStartup）并做整机重启复验；
- 生产库离机备份 + 恢复演练；
- 集中日志/告警。

## 当前边界

- 生产已运行 release；WK-10/WP3 不在 release；
- 生产 `PlatformConsumption__Enabled` 未在本轮打开；
- `deploy/start-platform.ps1` 的证书环境变量仍只在开发工作区未提交，不属于 release；
- 整机重启尚未复验。

## Step 5 追加（2026-12-06 23:15）

- `deploy/preprod/pilot-data.ps1`：
  - `-Seed` 应用 `seed-pilot/*.sql`；
  - `-Reset -Confirm` 回滚预发布 VM 到 `Pilot-R1-Baseline-20261206` 并恢复健康；
  - `-Checkpoint` 创建新基线。
- 基线检查点：`Pilot-R1-Baseline-20261206`（2026-12-06 23:12）。
- `deploy/ci-local.ps1`：`-SkipTests` 已跑通，`eShop.Web.slnf` 构建 0 错误；完整测试待单独运行。
- `deploy/backup-production.ps1`：已手工执行成功，生成 `prod-all-20261206-231323.sql`（528MB）；已注册计划任务 `eShop-DB-Backup`（每天 03:00，SYSTEM）。
- 剩余：`/version` 端点、CI 接入代码托管、完整测试门禁。

## Step 6 已起步

- 生产数据库每日备份已落地（`E:\eShop-Data\backups`，保留 7 天）。
- 待做：移动测试入口、生产开机自启、集中日志/告警、整机重启复验。

## Step 6 追加（2026-12-06 23:18）

- USB 浏览器测试入口已打通：
  - 宿主 `127.0.0.1:8443` 端口转发到预发布 VM `443`；
  - `adb reverse tcp:8443 tcp:8443`；
  - 手机浏览器访问 `https://localhost:8443`；
  - 预发布 `AllowedHosts` 增加 `localhost;127.0.0.1`（仅预发布 Compose）；
  - 健康检查已从 400 修复到 200。
- 入口脚本：`deploy/usb-preprod.ps1 -Start` / `-Stop`。
- 限制：只解决手机浏览器页面；Android App 仍缺 mobile-bff/basket/ordering 和测试构建。
- 每日备份：`eShop-DB-Backup` 任务已用 SYSTEM 试跑成功，备份在 `E:\eShop-Data\backups`，脚本稳定副本在 `D:\eShop-Data\ops\backup-production.ps1`。
- 待做：生产开机自启、集中日志/告警、整机重启复验、`/version` 端点、完整测试门禁。

## Step 6 追加 · 健康巡检

- 新增 `deploy/health-watch.ps1`，稳定副本 `D:\eShop-Data\ops\health-watch.ps1`。
- 计划任务 `eShop-Health-Watch`：每 5 分钟检查本机与云端 `/gateway/health`，结果写入 `E:\eShop-Data\logs\health-watch.log`，失败时写 ALERT 并以非 0 退出。
- 已手工触发一次，`local=200 cloud=200`，任务返回 0。
- 仍缺：真正的告警通道（邮件/IM）、生产开机自启、整机重启复验。

## Step 5 · 版本门禁已可见

- release manifest 同时写入 `release.json` 和 `artifacts/bin/PlatformGateway/release/wwwroot/version.json`。
- 已验证：
  - `http://127.0.0.1:8080/version.json` 200；
  - `https://jieshanghui.cn/version.json` 200，返回 tag/commit/构建时间/SHA256。
- CI 构建门禁 `deploy/ci-local.ps1 -SkipTests` 已通过；完整测试在 DSH 会话内被测试宿主的临时文件权限挡住（1 项失败，203 项因未配置测试库跳过），需在普通管理员终端设置 `ESHOP_TEST_PLATFORM_CONNECTION`/`ESHOP_TEST_SHOP_CONNECTION` 后重跑，不能把当前结果写成“测试全绿”。

## Step 6 · 当前可用入口

- 生产：`https://jieshanghui.cn`，release `prod-2026.12.06`；
- 版本：`https://jieshanghui.cn/version.json`；
- 预发布：`https://172.25.66.160`；
- USB 手机浏览器：`https://localhost:8443`（先运行 `deploy/usb-preprod.ps1 -Start`，需接受自签证书）；
- 备份：`E:\eShop-Data\backups`，任务 `eShop-DB-Backup`；
- 巡检：`E:\eShop-Data\logs\health-watch.log`，任务 `eShop-Health-Watch`。

## Step 6 · 开机自启已切换（待整机重启复验）

- 新增 `deploy/install-startup-task.ps1`：AtStartup + S4U + Highest，默认账户 `DESKTOP-MP3RLIK\Administrator`，失败重启 3 次。
- 已创建并运行 `eShop-AppHost-Startup`：
  - Trigger：AtStartup（BootTrigger）
  - LogonType：S4U
  - 任务 Running，生产 `/gateway/health` 200
- 原 `eShop-AppHost`（AtLogOn）已 Disabled，保留作回滚。
- 仍未做整机重启；重启后需确认 `eShop-AppHost-Startup` 自动运行、frpc 在、移动 BFF/gRPC 监听。
- 若重启失败，回滚：启用 `eShop-AppHost`，停止/禁用 `eShop-AppHost-Startup`。

## 自启边界（重要）

`eShop-AppHost-Startup` 已解决 AppHost 不依赖用户登录启动的问题，但 Docker Desktop 仍然在 Administrator 登录时由 HKCU Run 启动。整机重启后：

- AtStartup 任务会启动并重试 AppHost；
- Docker 引擎未就绪时，AppHost 会失败/重启；
- 只有 Administrator 登录、Docker Desktop 启动后，AppHost 才能稳定恢复。

因此不能把当前状态写成“完全无人值守”。要彻底解决，需要把 Docker 引擎改为开机服务，或把数据库/消息/缓存迁出 Docker Desktop。该边界已记录，等后续决定。

## 告警

- `health-watch.ps1` 失败时写日志、写 Windows Application 事件（ID 9001），并可选 POST 到 `ESHOP_ALERT_WEBHOOK`。
- 当前未配置 webhook，仍只有本机日志/事件，没有外部告警通道。

## 2026-12-06 23:3x · 健康检查适配 AtStartup

- `deploy/health-check.ps1` 现在优先检查 `eShop-AppHost-Startup`（Ready/Running），旧 `eShop-AppHost` 只作回滚保留。
- 日志目录改为当前任务工作目录下的 `artifacts\logs`，不再误读开发工作区日志。
- 重新执行：`eShop-AppHost-Startup` Running、入口存在、云端/本机全绿，`全部通过`。
