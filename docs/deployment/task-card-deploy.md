# 任务卡：eShop 平台「公网部署配置固化」与发布链路打通

> 交给编程工具（Codex / Claude Code / Cursor 等）执行。本卡片自包含，不需要额外上下文。
> 仓库路径：`D:\netmaui\eShop`　分支基线：`main`（当前有未提交改动，先 `git stash` 或新开分支）

---

## 1. 背景

平台（多租户电商 SaaS）已经用下面这套链路在公网跑通，但**配置全靠手工环境变量**，重启即失效：

```
微信/浏览器 → https://jieshanghui.cn (Nginx, Let's Encrypt)
            → 127.0.0.1:8080 (frps) → frpc 隧道
            → 本地 PlatformGateway (8080)
            → Identity(5223) / PlatformAdmin(50858)
            → Postgres / Redis / RabbitMQ (Aspire 容器)
```

当前状态：

| 项 | 现状 |
|---|---|
| 域名 | `jieshanghui.cn`，A 记录指向 `1.94.227.232`，**未备案** |
| 证书 | Let's Encrypt，certbot 自动续期 |
| 启动方式 | `dotnet run --project src\eShop.AppHost` + 两个环境变量 |
| `PlatformGateway__PublicUrl` | `https://jieshanghui.cn`（**只存在于 shell 会话**） |
| `AllowedHosts` | `localhost;127.0.0.1;[::1];jieshanghui.cn;www.jieshanghui.cn;1.94.227.232`（同上） |
| `/api/shop-installation/releases/current` | 返回 **503**（无已发布版本，应用层语义） |

**核心问题：换一台机器、或重启一个终端，这套配置就丢了。** 本次任务把它固化进仓库。

---

## 2. 目标（全部满足才算完成）

1. **配置固化**：仓库内提供生产配置模板，域名、AllowedHosts、上游地址可通过配置文件或环境变量注入，不写死 IP，也不依赖 shell 会话。
2. **部署脚本**：`deploy/` 下一套脚本能在一台干净的 Ubuntu 22.04/24.04 上完成 frps + Nginx + 证书 + systemd 的安装与配置。
3. **发布链路**：平台后台能发布「通用安装包」，`/api/shop-installation/releases/current` 返回 200；若数据前提不满足，接口应返回**可读的错误**而不是裸 503。
4. **健康检查**：`/health` 至少覆盖数据库连通性；网关 `/gateway/health` 汇总上游状态。
5. **文档**：`docs/self-hosting/` 新增「公网部署（frp + Nginx + Let's Encrypt）」一节，步骤可直接照做。

---

## 3. 约束（必须遵守）

- **不改业务逻辑**，不动 `map-mall/` 静态页内容。
- **不提交任何密钥**：token、证书私钥、数据库密码、SSH 私钥一律不进仓库；模板里用 `__PLACEHOLDER__`。
- **保留** `GatewayExtensions.cs` 中「PublicUrl 必须是无路径 HTTPS」的校验，不要放宽。
- 目标框架 `net10.0`，遵守 `.editorconfig`；新增代码加中文注释。
- 改动必须可回滚；提交信息用中文，一个任务一个 commit。
- 不要修改 `artifacts/`、`bin/`、`obj/` 等构建产物。

---

## 4. 任务清单

### T1　配置固化（优先级最高）

- 新增 `src/PlatformGateway/appsettings.Production.json`：
  - `Urls`: `http://127.0.0.1:8080`
  - `AllowedHosts`: 从占位符读取，或改为在 `Program.cs` 里合并「配置项 + 默认回环」，**不再要求手工设环境变量**
  - `Gateway:PublicUrl` / `IdentityUpstream` / `PlatformUpstream` 保持可被环境变量覆盖
- AppHost（`src/eShop.AppHost/AppHost.cs`）读取 `PlatformGateway:PublicUrl` 时，支持从 `appsettings.Production.json` 或用户机密读取，缺失时给出**明确的中文报错**（说明该填什么），而不是抛 `InvalidOperationException` 裸异常。
- 验证：不设任何环境变量，`dotnet run --project src\eShop.AppHost -c Release` 能用配置文件里的域名起来。

### T2　部署脚本

在 `deploy/` 下提供（可参考仓库外已有的 `E:\deepSeekTemp\deploy\` 同名文件）：

| 文件 | 作用 |
|---|---|
| `frps.toml.template` | `bindPort=7000`、`proxyBindAddr=127.0.0.1`、token 占位 |
| `frps.service` | systemd 单元，`Restart=always` |
| `nginx-gateway.conf.template` | 443 + 证书 + `X-Forwarded-Proto https` + `proxy_read_timeout 120s` |
| `install-cloud.sh` | 幂等安装：检测 nginx/frps/certbot，缺失才装；证书用 `certbot --nginx` |
| `frpc.toml.template` | 本地客户端，指向 `serverAddr:7000` |

脚本要求：`set -euo pipefail`、每步有中文日志、重复执行不报错。

### T3　发布链路与 503 语义

- 定位 `/api/shop-installation/releases/current` 返回 503 的具体分支（大概率是 `PackageCacheRoot` 下没有发布记录）。
- 改为：**无发布时返回 200 + 空结果**，或返回 `404` 并带 `{ "code": "NO_RELEASE", "message": "尚未发布安装包" }`；同时保留真正的服务不可用为 503。
- 在 `docs/self-hosting/README.md` 补一节「如何发布第一个通用安装包」，含命令与前置条件。

### T4　健康检查

- `PlatformAdmin.API` 的 `/health` 增加数据库探针（EF Core `CanConnect` 或等价实现）。
- 网关 `/gateway/health` 返回结构改为：

```json
{ "service": "platform-gateway", "self": "ok",
  "upstreams": { "identity": "ok|down", "platform": "ok|down" } }
```

- 保持向后兼容：原有字段 `identityPath` / `platformPath` 不能删（客户端可能在用）。

### T5　文档

`docs/self-hosting/public-deployment.md`，内容：

1. 架构图（ASCII）
2. 云服务器初始化（安全组、UFW、宝塔注意项）
3. frps/frpc 配置
4. Nginx + Let's Encrypt（含未备案域名走 443 的说明）
5. 本地启动与自启（Windows 计划任务）
6. 常见故障：400 Invalid Host、502、308 循环、长轮询超时

---

## 5. 验收标准（逐条执行）

```powershell
# 1. 干净启动：不设环境变量，配置来自文件
dotnet run --project src\eShop.AppHost\eShop.AppHost.csproj -c Release
# 期望：网关监听 8080，日志显示 PublicUrl = https://jieshanghui.cn

# 2. 网关健康
curl -sk https://jieshanghui.cn/gateway/health
# 期望：200，upstreams 两项均 ok

# 3. OIDC issuer 一致
curl -sk https://jieshanghui.cn/identity/.well-known/openid-configuration
# 期望：issuer == https://jieshanghui.cn/identity

# 4. 未发布时的语义
curl -sk -o /dev/null -w "%{http_code}" https://jieshanghui.cn/api/shop-installation/releases/current
# 期望：200（空结果）或 404（带 NO_RELEASE），不再是裸 503

# 5. 根页面
curl -sk https://jieshanghui.cn/ | grep -o "<title>[^<]*</title>"
# 期望：<title>淘街 · 地图导航版淘宝（Demo）</title>

# 6. 测试
dotnet test --solution eShop.Web.slnf
# 期望：全绿
```

---

## 6. 已知坑（别踩）

| 现象 | 原因 | 处理 |
|---|---|---|
| 400 Bad Request | `AllowedHosts` 不含当前域名 | 把域名加进配置 |
| 308 循环跳转 | `Gateway:PublicUrl` 与实际访问域名不一致 | 两者必须一致，且为 HTTPS |
| frpc 启动报 `unknown field "log"` | TOML 里 `log` 写在了 `[[proxies]]` 之后 | `log` 段必须放在 `[[proxies]]` 之前 |
| 店主代理 25 秒断连 | Nginx `proxy_read_timeout` 小于 90s | 设为 120s |
| 503 但 `/health` 是 200 | 应用层无数据，不是链路故障 | 见 T3 |
| 外网 443 通、80 不通 | 未备案域名被云厂商拦 80 | 证书走 DNS-01，或先备案 |
| 网关只在 127.0.0.1:8080 | frps `proxyBindAddr=127.0.0.1` | 正常，别改成 0.0.0.0 |

---

## 7. 涉及文件

```
src/eShop.AppHost/AppHost.cs
src/eShop.AppHost/appsettings.json
src/PlatformGateway/Program.cs
src/PlatformGateway/appsettings.json
src/PlatformGateway/GatewayExtensions.cs        # 只读，理解约束
src/PlatformAdmin.API/                          # T3/T4
docs/self-hosting/README.md
docs/self-hosting/public-deployment.md          # 新增
deploy/                                          # 新增
```

---

## 8. 交付

1. 分支 `feat/public-deploy-hardening`，按 T1–T5 分 5 个 commit。
2. PR 描述附第 5 节 6 条命令的实际输出。
3. 明确列出「需要在服务器上手工执行」的步骤（本任务不改云服务器）。

---

## 9. 不要做

- 不要把 `jieshanghui.cn`、`1.94.227.232` 硬编码进 `Program.cs`。
- 不要为「未备案」做任何绕过封禁的技术手段。
- 不要动 `docker-compose`/Aspire 容器编排的生产化（另开任务）。
- 不要顺手重构无关代码。
