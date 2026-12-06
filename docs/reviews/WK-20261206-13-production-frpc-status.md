# WK-20261206-13 生产 frpc/AppHost 状态核查与恢复

- 日期：2026-12-06 14:50–15:45（北京时间）
- 性质：先只读核查，后按用户授权恢复生产；未改数据库、未换代码版本
- 结论：**frpc 隧道一直在，生产 AppHost 因 Aspire 启动环境问题未运行；已恢复，云端 `/gateway/health` 返回 200。** 移动 BFF 仍返回 503，待单独处理。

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

## 恢复过程与根因

1. 直接运行 `dotnet run` 复现失败：`The socket directory 'C:\Users\Administrator\.aspire\cli\bch' must not traverse a symbolic link.`
   - `C:\Users\Administrator\.aspire` 原为指向 `I:\aspire` 的 junction；Aspire 拒绝 socket 目录经过符号链接。
2. 将 `.aspire` 改为真实目录，`cli\bch`、`dev-certs` 也改为真实目录；`cache/dashboard/deployments/logs` 继续用 junction 指向 `I:`，避免复制 5 GB 数据。
3. 修复后 Aspire 仍会弹“安全警告”要求信任 `localhost` 证书；在计划任务的隐藏会话里没人点，任务一直挂起。已在桌面点“是”并执行 `aspire certs trust`，证书已信任。
4. 为避免 `dotnet run` 再进入 Aspire CLI 的证书交互，`deploy/start-platform.ps1` 改为：
   - 先 `dotnet build` AppHost；
   - 直接运行 `artifacts\bin\eShop.AppHost\release\eShop.AppHost.dll`；
   - 保留原有 PublicUrl/日志/崩溃重启逻辑。
5. 用计划任务启动，`eShop-AppHost` 处于 Running；本机 8080/11632/5221 监听恢复。

## 恢复结果

| 检查 | 结果 |
| --- | --- |
| 本机网关 | `http://127.0.0.1:8080/gateway/health` 200 |
| 身份 issuer | `https://jieshanghui.cn/identity` 正确 |
| 购物车 gRPC | 5221 监听 |
| 云端源站 | 固定 IP + `Host: jieshanghui.cn` 的 `/gateway/health` 200 |
| 计划任务 | `eShop-AppHost` Running；`eShopFrpc` Running |
| 移动 BFF | 11632 商品接口 200；先前 503 的根因不是 BFF 转发地址，而是 `platform-admin-api` FailedToStart，Catalog API 无法核实店铺销售状态后返回 503 |
| 全部健康检查 | `deploy/health-check.ps1` 全部通过 |
| 公网域名直连 | 本机网络仍返回 000（本机代理/阻断）；云端 200 已确认源站恢复 |

## 注意

- 当前生产运行的仍是工作区源码（HEAD `2190c100` + 未提交 WK-20261206-10/WP3/WK-11 改动）；可恢复不等于版本已固化，后续应整理提交/发布产物。
- `start-platform.ps1` 现在每次启动会构建 AppHost；构建失败会退出，不会带旧进程硬启动。
- 移动 BFF 的 503 已修复：根因是直接运行 AppHost DLL 时没有 launch profile，`platform-admin-api` 只有 http 端点，但 `ShopProvisioning__PlatformBaseUrl` 按 https 解析，导致平台管理服务 FailedToStart；Catalog API 无法核实店铺销售状态，返回“店铺销售状态暂时无法核实”503。启动脚本设置 `ESHOP_USE_HTTP_ENDPOINTS=1` 后，platform-admin-api、catalog 商品接口和移动 BFF 均恢复 200。
- 生产任务已重启并复验：本机 8080/11632/5221/50858/5222 监听，`health-check.ps1` 全部通过，云端 `/gateway/health` 200。
- 整机重启后的自动启动尚未复验；本轮只重启了 `eShop-AppHost` 任务，没有重启主机。

## 整机重启说明

`eShop-AppHost` 的触发器是 **AtLogOn**（用户 `DESKTOP-MP3RLIK\Administrator`），系统未配置自动登录。整机重启后会停在登录界面，AppHost 和 frpc 都要等 Administrator 登录后才启动，生产会一直不可用。

因此本轮只重启了 `eShop-AppHost` 任务，没有重启主机。若要做整机重启复验，需先决定：改用开机启动（服务化/计划任务 AtStartup）或配置自动登录；否则不能在无人值守时重启。
