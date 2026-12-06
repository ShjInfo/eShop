# eShop AppHost Windows 服务

这是生产 AppHost 的服务包装，目标是避免依赖 `eShop-AppHost` 计划任务的登录触发。

## 现状

- 服务代码已完成，发布到 `deploy/AppHostService/publish`。
- 以 `LocalSystem` 运行已验证失败：Aspire DCP / 开发证书依赖 Administrator 的用户配置，服务会在 DCP 阶段退出。
- 因此服务必须以 `DESKTOP-MP3RLIK\Administrator`（或同权限管理员）账户运行；密码只在安装时输入，脚本不保存明文。
- 当前生产暂用 `eShop-AppHost` 计划任务；安装脚本成功后会自动禁用它，失败则回滚。

## 安装

先发布：

```powershell
dotnet publish deploy\AppHostService\eShop.AppHostService.csproj -c Release -o deploy\AppHostService\publish
```

以管理员 PowerShell 运行，按提示输入 Administrator 密码：

```powershell
.\deploy\install-apphost-service.ps1
```

脚本会：

1. 注册 `eShopAppHost` 自动启动服务；
2. 设置管理员登录账户和失败重启；
3. 停止并禁用 `eShop-AppHost` 计划任务；
4. 启动服务并等待 `http://127.0.0.1:8080/gateway/health` 返回 200；
5. 失败则删除服务、恢复计划任务。

回滚：

```powershell
.\deploy\install-apphost-service.ps1 -Rollback
```

## 依赖限制

Docker Desktop 仍由 Administrator 登录时启动（HKCU Run），`com.docker.service` 是 Manual/Stopped。服务会等待 Docker 命名管道；如果整机重启后无人登录，Docker 不会就绪，服务只能等待，生产仍不可用。

要做到真正无人值守，需要先解决 Docker 引擎的开机启动（Docker Desktop 服务化/自动登录/把容器依赖迁出 Docker），这不在本服务包装的范围内。

