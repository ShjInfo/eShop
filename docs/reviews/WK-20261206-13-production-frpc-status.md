# WK-20261206-13 生产 frpc/AppHost 状态核查

- 日期：2026-12-06 14:5x（北京时间）
- 性质：只读核查；未启动/停止生产进程，未改配置
- 结论：**frpc 隧道在，生产 AppHost 不在；云端 Nginx 返回 502，正式站当前不可用。**

## 实测

| 检查 | 结果 |
| --- | --- |
| frpc 进程 | 运行中，PID 13508，启动于 2026-12-03 15:12:02，路径 `E:\deepSeekTemp\deploy\frpc.exe` |
| frpc 配置 | `serverAddr=1.94.227.232:7000`；三条代理 `platform-gateway:8080`、`mobile-bff:11632`、`basket-grpc:5221` 均指向 `127.0.0.1` |
| frpc 日志 | 反复出现 `connect to local service [127.0.0.1:8080] ... actively refused` / `i/o timeout`，最近到 14:22 |
| 本机监听 | 8080、11632、5221 均无监听；无 `dotnet`/AppHost 进程 |
| 计划任务 `eShop-AppHost` | 状态 Ready，上次运行 2026-12-03 15:12:12，`LastTaskResult=1`；无 `artifacts/logs/apphost-*.log` |
| 计划任务 `eShopFrpc` | 状态 Running |
| 本机 Docker | 只有 `postgres-81660f69`、`eventbus-81660f69` 在跑；无 platform/web/identity/catalog 服务 |
| 本机 `health-check.ps1` | 5 项失败：8080、issuer、11632、5221、AppHost 日志 |
| 云端固定 IP + Host | `https://1.94.227.232/gateway/health` 带 `Host: jieshanghui.cn` 返回 **502**，说明 Nginx 在、源站后端不在 |
| 公网域名直连 | 本机网络返回 000（本机代理/阻断），不能单凭此判断；固定 IP 的 502 已确认源站不可用 |

## 判断

- 这不是 Staging 或 `frpc` 配置问题，是**生产 AppHost 没起来**；frpc 隧道本身在运行。
- 生产后端最晚从 2026-12-03 15:12 起未运行；AppHost 任务上次返回 1，且没有生成日志，失败点未定位。
- 目前不能直接把正式站恢复归因于“frpc 断了”；需要先恢复 AppHost，再复验 8080/11632/5221 和公网 200。

## 恢复前必须注意

当前工作区有未提交的 WK-20261206-10/WP3/WK-11 改动，`start-platform.ps1` 是用 `dotnet run` 从**当前源码**启动。**不能直接在当前脏工作区启动生产**，否则会把未验收代码带上正式站。

恢复建议：

1. 先确认正式版应运行的提交/发布产物；用干净 worktree 或已发布产物启动，不用当前工作区。
2. 从该版本运行 `deploy/start-platform.ps1`，观察是否生成 `artifacts/logs/apphost-*.log`；若仍失败，先修启动环境/权限/路径。
3. 验证本机 `http://127.0.0.1:8080/gateway/health`、11632、5221 监听；再验云端 `Host` 请求和公网域名。
4. 恢复后检查 `eShop-AppHost` 计划任务为何 `LastTaskResult=1`，修开机自启，避免下次重启再次停摆。
5. 生产恢复后再继续 Staging 改造；Staging 不与生产共用进程/端口/库。

## 状态

**待授权恢复。** 本轮未启动生产、未改任务、未动数据库；只做了只读检查。
