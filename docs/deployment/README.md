# eShop 公网部署手册（开发机 + frp 隧道）

这份文档描述**现在实际在跑**的那套东西，不是目标架构。它把一个跑在开发机上的 Aspire 编排
暴露到公网，供 5~15 人试水；开发机一关，全站就不可用。

## 0. 拓扑

```
浏览器 / MAUI App
   │  https://jieshanghui.cn / https://m.jieshanghui.cn / https://grpc.jieshanghui.cn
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

- 平台和移动站点仍走 Nginx → frps，分别代理到 `127.0.0.1:8080`、`127.0.0.1:11632`。保留 `X-Forwarded-Proto https` 和 120 秒读取超时。frps 由 `frps.service` 托管，配置文件为 `/opt/frp/frps.toml`。8080、11632、5221 均只监听回环。
- Certbot 通过 Cloudflare **DNS-01** 申请及续期同一张 Let's Encrypt 证书，覆盖 `jieshanghui.cn` 和 `*.jieshanghui.cn`。Nginx 的各个站点共用 `/etc/letsencrypt/live/jieshanghui.cn/fullchain.pem` 和 `privkey.pem`。
- 本次生效的证书签发于 **2026-11-18 00:48（北京时间，强制续期验收）**，到期于 **2027-02-15 23:50:19（北京时间）**。续期配置在 `/etc/letsencrypt/renewal/jieshanghui.cn.conf`，验证器为 `dns-cloudflare`。
- Cloudflare DNS API Token 仅保存在服务器 `/root/.secrets/cloudflare.ini`，归 `root` 所有，权限为 `600`。令牌仅授予 `jieshanghui.cn` 的 DNS 编辑权限。轮换时在 Cloudflare **API Tokens** 生成新值，通过服务器终端更新文件中的 `dns_cloudflare_api_token`，随后运行 `certbot renew --dry-run`。
- `certbot.timer` 负责调度。成功续期后，`/etc/letsencrypt/renewal-hooks/deploy/reload-nginx.sh` 会先检查配置，再重载 Nginx。

### 证书续期失败会怎样

续期失败时 Nginx 继续提供当前证书，直至证书到期。到期后，平台、移动和购物车入口都会遇到 TLS 证书错误。未配置到期告警时，定期用 `certbot certificates` 检查到期时间，并用 `journalctl -u certbot.service` 检查续期结果。修复凭据或 DNS 问题后，先跑 `certbot renew --dry-run`，再按需要续签。

## 5. 购物车 gRPC 公网入口

客户端 Release 默认使用 `https://grpc.jieshanghui.cn`。云服务器的 `/etc/nginx/sites-available/grpc` 启用 443、TLS 和 HTTP/2，通过 `grpc_pass grpc://127.0.0.1:5221` 将请求交给 frps。Nginx 1.24 使用 `listen 443 ssl http2;`。

在云服务器上验证 Nginx 的 TLS 和 HTTP/2：

```bash
curl --http2 -sS -o /dev/null -w '%{http_version} %{http_code}\n' https://grpc.jieshanghui.cn/
openssl s_client -connect 127.0.0.1:443 -servername grpc.jieshanghui.cn -alpn h2 </dev/null 2>/dev/null | grep ALPN
```

根路径用于确认 HTTP/2 协商。完整业务验收需在手机上用测试账号执行加购、修改数量和删除。

### 回滚证书和 gRPC 变更

本次变更前备份为 `/root/nginx-backup-2026-11-18-002129` 和
`/root/letsencrypt-backup-2026-11-18-002129.tgz`。仅撤销 gRPC 时，从 Nginx 备份恢复
`sites-available/grpc`，再执行 `nginx -t && nginx -s reload`。完整回滚时先恢复两份备份中的
配置和证书，再检查并重载 Nginx。旧配置使用 HTTP-01，回滚后需继续跟进续期。

## 6. 验证清单

```powershell
# 本机一键自检：SDK / 网关 / issuer / BFF / 5221 / frpc / 两个计划任务 / 最近日志
.\deploy\health-check.ps1
```

通过的标准：网关 `/gateway/health` 返回 `platform-gateway`；issuer 等于 `https://jieshanghui.cn/identity`；
BFF 商品接口有数据；5221 在监听；frpc 进程在；两个计划任务 `Ready` 且入口文件存在。

云端源站检查应保留域名、SNI 和证书校验；下面只能证明源站正常，不能代替独立网络的外网验收：

```bash
curl --resolve jieshanghui.cn:443:127.0.0.1 https://jieshanghui.cn/gateway/health
curl --resolve jieshanghui.cn:443:127.0.0.1 https://jieshanghui.cn/identity/.well-known/openid-configuration | grep -o '"issuer":"[^"]*"'
```

在客户端网络运行 `./deploy/test-public-invitation.ps1`；指定 `-InvitationId '<有效名片 GUID>'` 可同时检查限时名片，`-OriginIp '1.94.227.232'` 可固定源站 IP 排除 DNS 差异，仍保留域名、SNI 和证书校验。使用 GET，不能用 HEAD 的 405 判为站点不可用。另用独立网络的 Chrome 打开实际分享链接，核对最小名片、倒计时、复制和客户端添加说明。详见 [邀请分享与公网 TLS 验收](contact-invitations-public.md)。

## 7. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| 本机 curl 域名直接 `ECONNRESET` / `000` | 可能存在 fake-IP 代理或上游连接阻断，不能只凭此认定为本机 TUN 故障 | 保留 SNI 固定真实 IP 复测，并与独立外网交叉检查；不关闭证书校验，不用无 SNI 成功代替浏览器验收 |
| 源站正常，外网带 SNI 失败，HTTP 返回 `403 / ADM` | 云厂商域名接入阻断；具体备案、接入、同步或其他限制须由控制台／工单核实 | 检查域名在当前接入商的备案与接入状态；已通过仍阻断时提交工单，不以改代理或更换证书代替解除阻断 |
| 400 Invalid Hostname | `AllowedHosts` 不含当前 Host，或进程级 `AllowedHosts` 污染了子项目 | 只让 AppHost 给网关注入；加域名进配置 |
| 308 循环跳转 | `Gateway:PublicUrl` 与实际访问域名不一致 | 两者必须一致且为 HTTPS |
| 登录报 issuer 不匹配 | 改了 `PublicUrl` 没重启 | 重启 AppHost，旧令牌作废 |
| 外网 502、`/health` 也拿不到 | 隧道在、后端没起 | `deploy\health-check.ps1`，看 `artifacts\logs\apphost-*.log` |
| frpc 报 `unknown field "log"` | TOML 里 `log` 段写在 `[[proxies]]` 之后 | `log` 段必须在 `[[proxies]]` 之前 |
| 店主代理 25 秒断连 | Nginx `proxy_read_timeout` 小于 90s | 设 120s |
| 外网 80 返回 `403` + `Server: ADM/2.1.1` | 云厂商未备案拦截，按来源/时段触发 | 证书续期使用 DNS-01，检查 Cloudflare 凭据和 Certbot 日志 |
| certbot 签完 gRPC 报 h2 不可用 | gRPC 站点未启用 HTTP/2 | 回看 `listen 443 ssl http2;`，nginx 1.24 不支持 `http2 on;` |
| 宝塔 SSL 页显示"未部署"但浏览器正常 | 证书是 certbot 签的，宝塔只认自己签的 | 不用管；别在宝塔里重复申请，会与 certbot 续期脱节 |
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
| `deploy/setup-cloud.sh` | 迁移现有平台网关站点到 `conf.d/eshop-gateway-public.conf` |
| `deploy/setup-mobile.sh` | 迁移现有移动 BFF 站点到 `conf.d/eshop-mobile-public.conf` |
| `scripts/update-nginx.sh` | 把 server_name 切到正式域名 |
| `scripts/get-frp.sh` | 从镜像下载 frp（GitHub 直连不通时用） |
| `templates/frps.toml` / `frps.service` | 服务端配置与 systemd 单元 |
| `templates/nginx-gateway.conf` | 网关反代片段（含 X-Forwarded-Proto 与长超时） |
| `templates/frpc.toml` | 客户端配置模板，**token 已脱敏** |

迁移前先核对现有站点。首次以 root 分别执行 `bash deploy/setup-cloud.sh --migrate-existing` 和 `bash deploy/setup-mobile.sh --migrate-existing`。脚本备份 `/etc/nginx`，沿用原站点配置，只移动启用入口。以后重跑可省去参数，已托管的配置直接跳过。回滚时应用备份中的原站点入口，并移除相应 `conf.d` 文件，再检查并重载 Nginx。

### 注意

- `frpc.exe`（约 15MB）与 `frpc-local.toml` 未入库，token、证书私钥、SSH 私钥同样不入库。
- 脚本都是幂等的，重复执行不会破坏既有配置，但会覆盖同名站点文件与同名计划任务。

### 商品详情页加购与购物车计数

公开详情支持登录后单品加一、组合整组加购；数量提示区分单品件数、组合组数和展开后的实物总件数。Chrome、本机真实后端和独立 PostgreSQL 读取已复验，相关测试 12/12 通过。

详见[功能、配置及验收证据](product-share-cart.md)。华为云 443 继续搁置。

客户端卡片、图片右键复制链接及 Windows Debug 预览的对应验收，见[客户端商品卡片与分享链接](client-product-cards.md)。
