# eShop 公网部署手册（开发机 + frp 隧道）

这份文档描述**现在实际在跑**的那套东西，不是目标架构。它把一个跑在开发机上的 Aspire 编排
暴露到公网，供 5~15 人试水；开发机一关，全站就不可用。

## 0. 拓扑

```
浏览器 / MAUI App
   │  https://jieshanghui.cn        https://m.jieshanghui.cn
   ▼
云服务器 1.94.227.232   Nginx 1.24 (Ubuntu) + Let's Encrypt
   │  127.0.0.1:8080 / 127.0.0.1:11632 / 127.0.0.1:5221
   ▼
frps :7000  ←──  frpc 隧道（跑在开发机）
   │
   ▼
开发机 D:\netmaui\eShop   Aspire AppHost
   ├─ platform-gateway      127.0.0.1:8080   → Identity / PlatformAdmin
   ├─ mobile-bff            127.0.0.1:11632  → catalog / shop / orders / identity
   └─ basket gRPC           127.0.0.1:5221
        Postgres / Redis / RabbitMQ 作为容器由 AppHost 拉起
```

## 1. 本机侧：启动与开机自启

**启动入口只有一个**：`deploy\start-platform.ps1`。

```powershell
# 只解析配置、不启动进程，先确认对外地址对不对
powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\start-platform.ps1 -CheckOnly

# 正式启动（前台，日志同时写入 artifacts\logs\apphost-yyyyMMdd.log）
powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\start-platform.ps1
```

脚本做四件事：读 `src/eShop.AppHost/appsettings.json` 得到对外地址 → 校验它必须是无路径的
HTTPS → 注入 `PlatformGateway__PublicUrl` 与 `MobileBff__PublicHost`（同时清掉会污染子进程的
`AllowedHosts`）→ `dotnet run -c Release`，退出后 15 秒自动重启。

注册开机自启（需要管理员）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\install-autostart.ps1
```

它注册两个计划任务：

| 任务 | 运行内容 | 说明 |
|---|---|---|
| `eShop-AppHost` | `deploy\start-platform.ps1` | 登录即起，无执行时长限制 |
| `eShopFrpc` | `deploy\frpc-loop.cmd` | frpc 退出 5 秒后重连 |

> 2026-11-17 之前的老任务指向 `C:\Windows\Temp\run-eshop-apphost.cmd`，这个文件会被临时目录清理
> 删掉，机器重启后隧道还在、后端却起不来（外网 502）；老任务还带 8 小时执行上限，跑满即被杀。
> `install-autostart.ps1 -Unregister` 可回滚。

## 2. 配置的唯一事实源

| 键 | 位置 | 现值 |
|---|---|---|
| `PlatformGateway:PublicUrl` | `src/eShop.AppHost/appsettings.json` | `https://jieshanghui.cn` |
| `MobileBff:PublicHost` | 同上 | `m.jieshanghui.cn` |
| `AllowedHosts` / `Gateway:PublicUrl` | `src/PlatformGateway/appsettings.json` | 平台站 + m. + grpc. + 回环 |

优先级：命令行参数 > 环境变量 > appsettings.json。

三条硬约束：

1. `PublicUrl` 必须是无路径的 HTTPS，否则 `GatewayExtensions.cs:12-14` 直接抛异常；
2. 身份 issuer 由 `<PublicUrl>/identity` 派生，**改完必须重启**，否则旧令牌全部失效、登录开始报 issuer 不匹配；
3. 不要设进程级 `AllowedHosts`：它会被所有子项目继承，历史上表现为 BFF 全路由 `400 Invalid Hostname`。
   网关自己的白名单由 AppHost 按资源注入。

## 3. 隧道（frpc）

`frpc.exe` 与含 token 的 `frpc-local.toml` **不入库**，默认放在 `E:\deepSeekTemp\deploy`
（可用 `ESHOP_FRP_DIR` 覆盖）。三条代理：

| 名称 | 本地 | 远端（服务器回环） | 用途 |
|---|---|---|---|
| `platform-gateway` | 8080 | 8080 | 平台站 / API / 身份 |
| `mobile-bff` | 11632 | 11632 | 移动端 BFF |
| `basket-grpc` | 5221 | 5221 | 购物车 gRPC |

改完配置先 `frpc.exe verify -c frpc-local.toml`，再结束 frpc 进程，`frpc-loop.cmd` 会在 5 秒内用新配置重连；
`frpc.log` 里应出现 `proxy added: [platform-gateway mobile-bff basket-grpc]`。

## 4. 云服务器侧

- 安全组只开 `22`、`80`、`443`、`7000` 与宝塔面板端口；**不要**开 8080/11632/5221——frps 的
  `proxyBindAddr=127.0.0.1` 让它们只在本机可达。
- **80 端口被云厂商拦**：未备案域名的 HTTP 请求返回 `403 非法阻断741`，只有 443 可用。
  证书因此不能走 HTTP-01，用 DNS-01 或 443 上的验证方式签发。
- Nginx 站点：`jieshanghui.cn` / `www` → 8080，`m.jieshanghui.cn` → 11632，均需显式
  `proxy_set_header X-Forwarded-Proto https`、`proxy_read_timeout 120s`（长轮询 25 秒）。
- frps 由 systemd 托管（`frps.service`），配置在 `/opt/frp/frps.toml`。

## 5. 欠账：购物车 gRPC 的公网入口

现状（2026-11-17 核对）：客户端 Release 默认 `EshopBasketBase = https://grpc.jieshanghui.cn`，
但**该子域没有 A 记录**（DoH 查询为空），服务器上也没有对应的 gRPC 站点。也就是说：
隧道已经通了 5221，但外面没有入口，真机加购仍然会失败。

两种收口方式，选一个：

**A. 子域名（长期更干净）**

1. 在域名商加 A 记录 `grpc` → `1.94.227.232`；
2. 用 DNS-01 为 `grpc.jieshanghui.cn` 签证书；
3. Nginx 新建站点（与 HTTP 站点不能共用同一个 443 server 块）：

```nginx
server {
    listen 443 ssl http2;
    server_name grpc.jieshanghui.cn;
    ssl_certificate     /etc/letsencrypt/live/grpc.jieshanghui.cn/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/grpc.jieshanghui.cn/privkey.pem;
    location / {
        grpc_pass grpc://127.0.0.1:5221;
        grpc_read_timeout 120s;
        grpc_send_timeout 120s;
    }
}
```

**B. 复用主域证书 + 独立端口（最快，不用动 DNS）**

安全组放行 8443，Nginx 加：

```nginx
server {
    listen 8443 ssl http2;
    server_name jieshanghui.cn;
    ssl_certificate     /etc/letsencrypt/live/jieshanghui.cn/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/jieshanghui.cn/privkey.pem;
    location / {
        grpc_pass grpc://127.0.0.1:5221;
        grpc_read_timeout 120s;
    }
}
```

客户端不改代码，发布时覆盖构建属性：
`dotnet publish -c Release -f net10.0-android -p:EshopBasketBase=https://jieshanghui.cn:8443`

验证（在服务器上执行，本机 DNS 会被本地代理接管，见第 7 节）：

```bash
grpcurl -insecure 127.0.0.1:5221 list        # 隧道本身
curl -sk --http2 -o /dev/null -w '%{http_code}\n' https://jieshanghui.cn:8443/   # 外层入口
```

## 6. 验证清单

```powershell
# 本机一键自检：SDK / 网关 / issuer / BFF / 5221 / frpc / 两个计划任务 / 最近日志
.\deploy\health-check.ps1
```

通过的标准：网关 `/gateway/health` 返回 `platform-gateway`；issuer 等于 `https://jieshanghui.cn/identity`；
BFF 商品接口有数据；5221 在监听；frpc 进程在；两个计划任务 `Ready` 且入口文件存在。

外网验证要在**服务器上**做（本机解析不可信）：

```bash
curl -sk https://127.0.0.1/gateway/health -H 'Host: jieshanghui.cn'
curl -sk https://127.0.0.1/identity/.well-known/openid-configuration -H 'Host: jieshanghui.cn' | grep -o '"issuer":"[^"]*"'
```

## 7. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| 本机 curl 域名直接 `ECONNRESET` / `000` | 本机装了 Clash Verge TUN（`Meta Tunnel`），域名解析到 `198.18.x.x` fake-ip，带 SNI 的握手被本地代理接管后重置 | 别在本机验外网；去服务器上验，或对真实 IP 直连（无 SNI） |
| 400 Invalid Hostname | `AllowedHosts` 不含当前 Host，或进程级 `AllowedHosts` 污染了子项目 | 只让 AppHost 给网关注入；加域名进配置 |
| 308 循环跳转 | `Gateway:PublicUrl` 与实际访问域名不一致 | 两者必须一致且为 HTTPS |
| 登录报 issuer 不匹配 | 改了 `PublicUrl` 没重启 | 重启 AppHost，旧令牌作废 |
| 外网 502、`/health` 也拿不到 | 隧道在、后端没起 | `deploy\health-check.ps1`，看 `artifacts\logs\apphost-*.log` |
| frpc 报 `unknown field "log"` | TOML 里 `log` 段写在 `[[proxies]]` 之后 | `log` 段必须在 `[[proxies]]` 之前 |
| 店主代理 25 秒断连 | Nginx `proxy_read_timeout` 小于 90s | 设 120s |
| 外网 443 通、80 不通 | 未备案域名被云厂商拦 80 | 见第 4 节，证书走 DNS-01 |
| 安装包下载打满带宽 | 200–400MB 走隧道，3M 带宽约 375KB/s | 迁对象存储 + CDN，接口改 302 |

## 8. 本目录内容

| 文件 | 说明 |
|---|---|
| `start-platform.ps1` | 本机启动入口：解析配置、校验 PublicUrl、拉起 AppHost、崩溃重启 |
| `install-autostart.ps1` | 注册/更新/删除 `eShop-AppHost` 与 `eShopFrpc` 计划任务 |
| `frpc-loop.cmd` | 隧道守护：frpc 退出 5 秒后重连 |
| `health-check.ps1` | 本机部署自检，任一项失败退出码 1 |
| `task-card-deploy.md` | 平台侧部署固化任务卡（历史，已部分落实） |
| `task-card-mobile.md` | 手机公网接入任务卡（T1–T6 已提交） |
| `scripts/setup-cloud.sh` | 云服务器一键：frps + 自签证书 + Nginx 站点 |
| `scripts/setup-mobile.sh` | mobile-bff 站点 + Let's Encrypt 证书 |
| `scripts/update-nginx.sh` | 把 server_name 切到正式域名 |
| `scripts/get-frp.sh` | 从镜像下载 frp（GitHub 直连不通时用） |
| `templates/frps.toml` / `frps.service` | 服务端配置与 systemd 单元 |
| `templates/nginx-gateway.conf` | 网关反代片段（含 X-Forwarded-Proto 与长超时） |
| `templates/frpc.toml` | 客户端配置模板，**token 已脱敏** |

### 注意

- `frpc.exe`（约 15MB）与 `frpc-local.toml` 未入库，token、证书私钥、SSH 私钥同样不入库。
- 脚本都是幂等的，重复执行不会破坏既有配置，但会覆盖同名站点文件与同名计划任务。
