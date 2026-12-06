# WK-20261206-14 生产 AppHost 服务化

- 日期：2026-12-06
- 状态：服务代码与安装脚本已备；**待管理员服务账户凭据**；生产暂用计划任务
- 目标：整机重启后不依赖 `eShop-AppHost` 的 AtLogOn，由 Windows 服务自动拉起 AppHost

## 已完成

- 新增 `deploy/AppHostService`：
  - Windows 服务包装，启动 `deploy/start-platform.ps1`；
  - 等待 Docker 命名管道，Docker 未就绪时每 15 秒重试；
  - 记录 `artifacts/logs/apphost-service.log` 和子进程输出；
  - 停止服务时结束 AppHost 进程树。
- 新增 `deploy/install-apphost-service.ps1`：
  - 以管理员账户注册 `eShopAppHost` 自动服务；
  - 输入账户密码，不保存明文；
  - 启动后等待 8080 健康检查；失败自动删除服务并恢复计划任务；
  - `-Rollback` 可手工回滚。
- 服务已构建、发布，并做过 LocalSystem 启动验证。

## 已验证的阻塞

以 `LocalSystem` 运行时，服务能启动 `start-platform.ps1`，但 AppHost 在 Aspire DCP 阶段失败：

- `No trusted Aspire development certificate was found`；
- DCP Kubernetes watch 超时，AppHost 退出；
- 根因是 Aspire DCP / 开发证书 / Docker 配置绑定 Administrator 用户，SYSTEM 没有同一套 `.aspire`、证书和用户环境。

因此服务不能以 LocalSystem 运行；必须用 `DESKTOP-MP3RLIK\Administrator`（或同权限管理员）账户。密码不能在会话里明文传递，需要在本机 `install-apphost-service.ps1` 的 `Read-Host` 提示中输入。

## 当前状态

- `eShopAppHost` 服务已删除，未残留。
- `eShop-AppHost` 计划任务已重新启用并运行。
- 生产健康检查全部通过：8080、issuer、11632、5221、frpc、AppHost 任务；云端 `/gateway/health` 200。
- `deploy/start-platform.ps1` 保持直接运行 AppHost DLL，并含 `ESHOP_USE_HTTP_ENDPOINTS=1`、开发证书 PFX 配置。

## 下一步

1. 在本机以管理员运行：

   ```powershell
   dotnet publish deploy\AppHostService\eShop.AppHostService.csproj -c Release -o deploy\AppHostService\publish
   .\deploy\install-apphost-service.ps1
   ```

   在提示中输入 Administrator 密码。

2. 脚本成功后确认：
   - `Get-Service eShopAppHost` 为 Running、Automatic；
   - `eShop-AppHost` 计划任务为 Disabled；
   - `http://127.0.0.1:8080/gateway/health` 200；
   - `deploy/health-check.ps1` 全部通过。

3. 再做整机重启复验；注意 Docker Desktop 仍依赖 Administrator 登录（HKCU Run），无人登录时服务会等待 Docker，生产不会恢复。

4. 若服务启动失败，脚本会自动回滚计划任务；查看 `artifacts/logs/apphost-service.log` 和 `apphost-service-child.log`。

## 验收标准

- 服务开机自动启动（不依赖 AtLogOn），`eShopAppHost` Running；
- AppHost/网关/移动 BFF/gRPC 健康；
- 计划任务已禁用，无双重启动；
- 停止服务能停掉 AppHost 进程树；
- 整机重启后按当前 Docker 登录依赖如实记录，不把“服务启动”写成“无人值守已成立”。


## 2026-12-06 安装尝试与回滚

- 安装窗口输入密码后，脚本创建了 `eShopAppHost` 服务并禁用了 `eShop-AppHost` 任务，但服务未启动成功，8080 无监听，云端短暂 502。
- 已停止并删除 `eShopAppHost`，重新启用并启动 `eShop-AppHost`；`health-check.ps1` 全部通过，云端 `/gateway/health` 200。
- 失败原因需看 `artifacts/logs/apphost-service.log` 和服务账户启动日志；在确认服务能健康启动前，不再自动切换任务。
- 安装脚本需要改：服务健康前不要禁用任务，或增加独立 watchdog；当前状态保持计划任务，服务化待重新验证。
