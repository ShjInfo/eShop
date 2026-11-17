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
- **80 端口是"时通时断"的**，别凭一次探测下结论：
  - 2026-11-17 从开发机对 `1.94.227.232:80` 发任意 Host、任意路径（含 `/.well-known/acme-challenge/`），
    全部返回云厂商拦截页 `HTTP/1.1 403 Forbidden` + `Server: ADM/2.1.1` + `非法阻断<编号>`；
  - 同一天在服务器上 `certbot --nginx` 用 **HTTP-01 文件验证**给 `m.jieshanghui.cn` 签成功了
    （证书 `notAfter Feb 15 11:04:49 2027`）。
  结论：拦截按来源/时段触发，既不能据它判断 80 不可用，也不能假定 80 稳定可用。签证书前先跑一次
  `certbot --nginx -d <域名> --dry-run` 探路，失败再退回 DNS-01。
- **证书是 certbot 签的，不是宝塔签的**：文件在 `/etc/letsencrypt/live/<域名>/`，Nginx 直接引用；
  `certbot.timer` 负责续期。宝塔 SSL 页显示"未部署"属正常，**不要**在宝塔里对同一域名再申请一次——
  宝塔会改写 Nginx 指向它自己的证书路径，与 certbot 续期脱节，过期都没人发现。
- Nginx 站点：`jieshanghui.cn` / `www` → 8080，`m.jieshanghui.cn` → 11632，均需显式
  `proxy_set_header X-Forwarded-Proto https`、`proxy_read_timeout 120s`（长轮询 25 秒）。
- frps 由 systemd 托管（`frps.service`），配置在 `/opt/frp/frps.toml`。

## 5. 欠账：购物车 gRPC 的公网入口

现状（2026-11-17 核对）：客户端 Release 默认 `EshopBasketBase = https://grpc.jieshanghui.cn`，
但**该子域没有 A 记录**（DoH 查询为空），服务器上也没有对应站点。隧道那侧已经通了
（`basket-grpc` 把 5221 映射到服务器回环），缺的是"名字 + 证书 + server 块"三样。

**选定方案：子域 `grpc.jieshanghui.cn` + 443 + HTTP-01**，与客户端默认值一致，App 不用改代码。

顺序不能颠倒：

1. 域名商加 A 记录 `grpc` → `1.94.227.232`，等权威 NS 生效（`dig @ns11.xincache.com grpc.jieshanghui.cn`）。
2. **先建一个带 `server_name` 的 80 站点**，否则 `certbot --nginx` 找不到匹配的 server 块会直接失败。
   这里**不要**写 `location / { return 301 ...; }`——certbot 会把这行原样带进 443 块，gRPC 会自己跳自己：

```nginx
server {
    listen 80;
    server_name grpc.jieshanghui.cn;
}
```

3. 签证书，先 `--dry-run` 探路，再正式签：

```bash
certbot --nginx -d grpc.jieshanghui.cn --non-interactive --agree-tos -m admin@jieshanghui.cn --redirect --dry-run
certbot --nginx -d grpc.jieshanghui.cn --non-interactive --agree-tos -m admin@jieshanghui.cn --redirect
```

4. 把 443 块改成 gRPC（证书路径 certbot 已写好，只动 location 和 listen）：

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

**坑**：certbot 改写 `listen` 行时可能把 `http2` 丢掉。这台机器是 nginx 1.24，只能用
`listen 443 ssl http2;` 这种写法（`http2 on;` 要 1.25.1 之后）。gRPC 拿不到 h2 就直接失败，签完必须回看这一行。

**兜底方案：主域证书 + 8443**（不想动 DNS，或 HTTP-01 签不下来时）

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

安全组放行 8443，客户端发布时覆盖构建属性：
`dotnet publish -c Release -f net10.0-android -p:EshopBasketBase=https://jieshanghui.cn:8443`

验证（在服务器上执行，本机 DNS 被本地代理接管，见第 7 节）：

```bash
grpcurl -insecure 127.0.0.1:5221 list                                                      # 隧道本身
curl -sk --http2 -o /dev/null -w '%{http_version} %{http_code}\n' https://grpc.jieshanghui.cn/   # 协议必须是 2
certbot certificates | grep -A3 grpc                                                       # 证书存在且未过期
```

**续期风险**：证书靠 `certbot.timer` 自动续，但续期失败不会有任何提示，90 天后整站才炸。
`certbot renew --dry-run` 之外，再加一条到期巡检（见 `health-check.ps1` 的思路，从服务器侧跑）。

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
| 外网 80 返回 `403` + `Server: ADM/2.1.1` | 云厂商未备案拦截，按来源/时段触发 | 用 `certbot --dry-run` 探路；能签就走 HTTP-01，不能就退 DNS-01 或 8443 |
| certbot 签完 gRPC 报 h2 不可用 | certbot 改写 `listen` 时丢了 `http2` | 回看 `listen 443 ssl http2;`，nginx 1.24 不支持 `http2 on;` |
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
