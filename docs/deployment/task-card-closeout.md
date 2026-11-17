# 任务卡：公网部署收口（证书续期、gRPC 入口、站点脚本化、客户端发布）

> 交给编程工具执行。本卡自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　服务器：`root@1.94.227.232`（已配公钥）
> 基线分支：`fix/clientapp-release-build`（含提交 `1583cf3`）

---

## 1. 现状快照（2026-11-17 21:40 实测，不要重复验证）

| 项 | 状态 |
|---|---|
| 平台站 `https://jieshanghui.cn` | 200，网关 `/gateway/health` 正常 |
| 移动 BFF `https://m.jieshanghui.cn` | 200，商品接口 101 条 |
| 购物车 gRPC `grpc.jieshanghui.cn` | **A 记录已加**（三家 DoH 解析器都指向 1.94.227.232），但**无站点、无证书** |
| 证书 | 两张 LE：`jieshanghui.cn`、`m.jieshanghui.cn`，均到 2027-02-15，**都靠 HTTP-01 续期** |
| 80 端口 | 被云厂商未备案拦截（外部访问任意 Host/路径返回 `403` + `Server: ADM/2.1.1`），**LE 验证也已被拦** |
| 443 端口 | 正常，手机 4G 实测可开 |
| frp | frps 0.61.1 systemd 托管；三条隧道 8080 / 11632 / 5221 均已通 |
| 客户端 Release 构建 | 已修好（`1583cf3`）：0 错误 24 警告，含 `NoWarn;XC0045` 的临时处置 |

**结论：80 端口在可预见的一段时间内不可用，任何依赖 HTTP-01 的证书签发/续期都是死路。**

---

## 2. 目标（全部满足才算完成）

1. **证书不再依赖 80**：签一张泛域名 `*.jieshanghui.cn`（含 `jieshanghui.cn`），走 DNS-01，`certbot renew --dry-run` 通过。
2. **gRPC 入口可用**：`grpc.jieshanghui.cn:443` → `grpc_pass grpc://127.0.0.1:5221`，ALPN 协商出 `h2`，App 里加购/改数量/删除全部成功。
3. **站点脚本化**：三个站点全部由 `conf.d/eshop-*.conf` 管理，`deploy/setup-*.sh` 可幂等重跑。
4. **客户端可发布**：B5 两处修正；`XC0045` 逐个消账后从 `NoWarn` 移除，Release 全量构建 0 错误。
5. **守护自恢复**：开发机重启后 5 分钟内 `deploy\health-check.ps1` 全绿。

---

## 3. 约束与禁区

- 不改业务逻辑，不动 `map-mall/` 静态页。
- **不要提交任何密钥**：Cloudflare API Token、证书私钥、frp token、数据库密码一律不进仓库，模板用 `__PLACEHOLDER__`。
- **不要用 HTTP-01 兜底**，也不要为了续期去动 80 端口或做任何绕过未备案拦截的手段。
- **不要在宝塔面板里申请证书**：宝塔只认自己签的，会改写 Nginx 指向，与 certbot 续期脱节。
- 保留 `GatewayExtensions.cs` 里「PublicUrl 必须无路径 HTTPS」的校验，不要放宽。
- 服务器每次改动前先备份：`cp -a /etc/nginx /root/nginx-backup-$(date +%F-%H%M)`、`tar czf /root/letsencrypt-backup-$(date +%F).tgz /etc/letsencrypt`。
- 一个任务一个 commit，提交信息中文，附**可复核**的命令输出（不接受自述"已完成"）。
- 不要动 `artifacts/`、`bin/`、`obj/`。

**权限前提**：执行者具备本机管理员权限与服务器 root SSH。因此 T1b / T2 / T3 / T4 / T6 一律自己执行，不等人工。只有两处需要外部账号，有就做、没有就**停下来要**：

1. 新网互联域名控制台（改 NS）；
2. Cloudflare 账号（建 zone、生成 API Token）。

凭据只用即弃，不得写进仓库、日志、PR 或任何持久文件。

**护栏（权限越大越要守）**：

- 生产变更前先备份 `/etc/nginx`、`/etc/letsencrypt`、`crontab -l`；
- 不改云厂商安全组、不改 UFW（本卡不涉及端口变更）；
- 不重启整机，只用 `nginx -s reload`、`systemctl restart|reload <单个单元>` 这类最小动作；
- 域名商后台只动 NS 与 DNS 记录，不动注册信息、实名、联系人；
- 每完成一个 T 立刻跑该 T 的验收命令，不通过先回滚，不要连做三步再一起验。

---

## 4. 任务清单

### T0　登录 500（**已于 2026-11-17 23:17 修复并验证，不要再动**）

> 修复提交 d1b6676（+ 391964c 修启动脚本）。现状：GET /identity/connect/authorize
> 外网返回 **302 → /identity/Account/Login?ReturnUrl=...**，health-check 11 项全绿。
> 下面保留问题记录，供以后排查同类空值异常参考。

`GET /identity/connect/authorize` 对任何未登录请求返回 **500**：

```
System.ArgumentNullException: Value cannot be null. (Parameter 'redirectUrl')
  at Duende.IdentityServer.Endpoints.Results.LoginPageResult..ctor(...)
```

根因：Duende IdentityServer 7 不再为 `UserInteraction` 提供默认地址，而
`src/Identity.API/Program.cs` 的 `AddIdentityServer(options => { ... })` 里没有设置 `LoginUrl`，
需要交互时 `LoginPageResult` 拿到 null 直接抛异常。回归起点是 `f8d06dc`（11-15 PostgreSQL baseline）。

修复（`src/Identity.API/Program.cs`，`AddIdentityServer` 内）：

```csharp
// Duende 7 取消了对交互页地址的默认值，缺 LoginUrl 时 authorize 直接 500。
options.UserInteraction.LoginUrl = "/Account/Login";
options.UserInteraction.LogoutUrl = "/Account/Logout";
```

路径不带 `/identity` 前缀：网关已剥掉前缀，身份服务自身路由就是 `/Account/Login`
（实测 `/identity/Account/Login` 与 `/identity/Account/Logout` 均 200）。

**验收**：

```bash
CH=$(openssl rand -base64 32 | tr '+/' '-_' | tr -d '=')
curl -sk -o /dev/null -w '%{http_code} %{redirect_url}\n' \
  "https://jieshanghui.cn/identity/connect/authorize?client_id=maui&response_type=code&scope=openid%20profile%20roles%20basket%20orders%20shops%20platform-admin%20offline_access&redirect_uri=maui%3A%2F%2Fauthcallback&state=x&nonce=x&code_challenge=$CH&code_challenge_method=S256"
# 期望：302 https://jieshanghui.cn/identity/Account/Login?ReturnUrl=...
```

再在手机 Release 包上走一遍：系统浏览器打开登录页 → 输入账号密码 → 跳回 App → 能取到用户信息。

**现状（供对照）**：已实测通的链路是 `/gateway/health` 200、OIDC discovery 200（issuer 正确）、
`/identity/Account/Login` 200、`/catalog-api/...` 200。只有 authorize 这一步 500。

---

### T1　DNS-01 能力落地（本卡前置）

**判定路径**：域名在新网互联（`ns11/ns12.xincache.com`）。先确认能否改 NS：

```bash
dig @ns11.xincache.com jieshanghui.cn NS +short
```

- **推荐：迁 Cloudflare**（免费、API 稳定、支持泛域名、`certbot-dns-cloudflare` 是官方插件）。
- **退路：留新网**，每次续期手工加 `_acme-challenge` TXT（一年两次，接受人工成本）。
- 不推荐：华为云 DNS（certbot 插件是社区的，出问题不好查）。

**T1a　账号侧动作**（有登录态就自己做，没有就停下来要凭据，不要绕过）：

> **进展（2026-11-17 23:50）**：NS 已迁 Cloudflare 并生效；四条 A 记录（`@`/`www`/`m`/`grpc`）
> 均为 DNS only。API Token 已生成并验证：`/user/tokens/verify` 返回 `success=true, status=active`，
> zone 查询返回 `jieshanghui.cn / active`。权限 `Zone.DNS:Edit`、限定该 zone、无过期时间。
> 剩下要做的只有把它落到服务器 `/root/.secrets/cloudflare.ini`（`chmod 600`）并跑 T1b。

1. Cloudflare 建 zone（域名 `jieshanghui.cn`），拿到分配的两个 NS；
2. 在新网后台把 NS 改为那两个（只改 NS，不动注册信息、实名、联系人）；
3. Cloudflare 里补全记录：A `@` / `www` / `m` / `grpc` → `1.94.227.232`，**全部 DNS only（灰云）**，不要开代理；
4. Cloudflare 生成 API Token：权限 `Zone.DNS:Edit`，只授权该 zone。

**T1b　服务器侧**（你自己做）：

**执行**：

```bash
apt-get install -y python3-certbot-dns-cloudflare
mkdir -p /root/.secrets && chmod 700 /root/.secrets
cat > /root/.secrets/cloudflare.ini <<'EOF'
dns_cloudflare_api_token = <TOKEN>
EOF
chmod 600 /root/.secrets/cloudflare.ini

certbot certonly --dns-cloudflare \
  --dns-cloudflare-credentials /root/.secrets/cloudflare.ini \
  --dns-cloudflare-propagation-seconds 60 \
  -d '*.jieshanghui.cn' -d 'jieshanghui.cn' \
  --cert-name jieshanghui.cn \
  --non-interactive --agree-tos -m admin@jieshanghui.cn
```

用 `--cert-name jieshanghui.cn` 复用现有证书谱系，`/etc/letsencrypt/live/jieshanghui.cn/` 路径不变，现有站点不用改路径。

**验收**：

```bash
certbot certificates | grep -A6 'Certificate Name: jieshanghui.cn'   # SAN 含 *.jieshanghui.cn
certbot renew --dry-run                                             # 必须成功，且日志里没有 http-01
```

### T2　三个站点统一用泛域名证书

把 `m.jieshanghui.cn` 站点的证书路径从 `/etc/letsencrypt/live/m.jieshanghui.cn/` 改到 `/etc/letsencrypt/live/jieshanghui.cn/`（`m.` 那张先留着，验证通过再 `certbot delete --cert-name m.jieshanghui.cn`）。

**验收**（三个名字逐一验，注意证书 subject 都是 `CN=jieshanghui.cn` 属正常，关键是 SAN 覆盖）：

```bash
for h in jieshanghui.cn m.jieshanghui.cn grpc.jieshanghui.cn; do
  echo "== $h"
  openssl s_client -connect 127.0.0.1:443 -servername $h </dev/null 2>/dev/null \
    | openssl x509 -noout -subject -enddate -ext subjectAltName
done
```

### T3　gRPC 站点

新建 `/etc/nginx/conf.d/eshop-grpc-public.conf`：

```nginx
server {
    listen 443 ssl http2;
    server_name grpc.jieshanghui.cn;
    ssl_certificate     /etc/letsencrypt/live/jieshanghui.cn/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/jieshanghui.cn/privkey.pem;

    location / {
        grpc_pass grpc://127.0.0.1:5221;
        grpc_read_timeout 120s;
        grpc_send_timeout 120s;
    }
}
```

**注意**：gRPC 不能和 HTTP 站点挤同一个 443 server 块；确认这台机上没有别的 `default_server` 抢 443。Nginx 是 1.24，只能用 `listen ... http2`，`http2 on;` 要 1.25.1+。

**验收**（三条都要过）：

```bash
nginx -t && nginx -s reload
nginx -T | sed -n '/server_name grpc.jieshanghui.cn/,/^}/p'      # 看 grpc_pass 与 http2
curl -sk --http2 -o /dev/null -w '%{http_version} %{http_code}\n' https://grpc.jieshanghui.cn/   # 输出必须是 2 ...
openssl s_client -connect 127.0.0.1:443 -servername grpc.jieshanghui.cn -alpn h2 </dev/null 2>/dev/null | grep ALPN
```

最后在 App 里实测：加购、改数量、删除，抓不到 `Unavailable` 才算过。

### T4　站点脚本化

现状是两个站点手工放在 `/etc/nginx/sites-available/{gateway,mobile}`，而 `deploy/setup-mobile.sh` 检测到"非托管站点"会拒绝执行（B4）。要求：

1. 备份后把两个站点迁到 `/etc/nginx/conf.d/eshop-gateway-public.conf`、`eshop-mobile-public.conf`，删除 `sites-enabled` 里的同名 symlink；
2. 脚本改为：目标文件已是脚本生成的就跳过，不是脚本生成的就**提示迁移并退出**（不要静默覆盖人工配置）；
3. 脚本执行前自动备份到 `/root/nginx-backup-<时间戳>`。

**验收**：连跑两次 `bash deploy/setup-cloud.sh && bash deploy/setup-mobile.sh`，第二次零改动（`nginx -T` 前后 diff 为空），服务不中断。

### T5　客户端收尾

已修（不要重做）：`NotificationsView` 命名空间、`ShopOperationsViewModel` 的 `List<T>`、`CatalogView`/`OrderDetailView` 的 `x:DataType`。

本任务要做的：

1. **B5-a**：`src/ClientApp/Services/Settings/LocalBackendEndpoints.cs` 的 `ReadBuildEndpoint` 返回空串时不会回退（`??` 只挡 null），改 `string.IsNullOrWhiteSpace` 判断。
2. **B5-b**：`src/eShop.AppHost/AppHost.cs` 的 `gatewayHosts` 去掉了 `MobileBff:PublicHost` 的注入——移动流量走 BFF，平台网关不该接受移动域名。删掉，别只注释。
3. **XC0045 消账**：把 XC0045 涉及的模板绑定逐个补上 `x:DataType`（当前 7 个文件、37 条；推荐直接写在绑定里，例如 `{Binding DetailsCommand, Source={RelativeSource AncestorType={x:Type vm:ShopWorkspaceViewModel}}, x:DataType=vm:ShopWorkspaceViewModel}`），改完从 `src/ClientApp/ClientApp.csproj` 的 `NoWarn` 里**删掉 `XC0045`**。

**验收（硬指标，缺一不可）**：

```powershell
dotnet build src\ClientApp\ClientApp.csproj -c Release -f net10.0-windows10.0.19041.0 -t:Rebuild
# 期望 0 错误；且 csproj 的 NoWarn 里没有 XC0045
```

> 陷阱：增量构建会跳过 XamlC 给出**假通过**。判断前必须加 `-t:Rebuild`。

### T6　守护与自恢复

1. 用管理员权限执行：
   ```powershell
   cd D:\netmaui\eShop
   powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\install-autostart.ps1
   ```
2. 按脚本输出停掉旧实例，用 `deploy\start-platform.ps1` 重新拉起。
3. 重启开发机验证自恢复。

**验收**：重启后 5 分钟内 `.\deploy\health-check.ps1` 全绿（重点看两条：`eShop-AppHost` 入口文件存在、两个任务 `Running`）。

---

## 5. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | `certbot certificates` | 泛域名证书，SAN 含 `*.jieshanghui.cn` |
| 2 | `certbot renew --dry-run` | 成功，不出现 http-01 |
| 3 | 三个子域的证书 SAN | 均覆盖，无浏览器告警 |
| 4 | `curl --http2 https://grpc.jieshanghui.cn/` | `%{http_version}` = 2 |
| 5 | `openssl ... -alpn h2` | `ALPN protocol: h2` |
| 6 | App 加购/改量/删除 | 全部成功 |
| 7 | 重跑两个 setup 脚本 | 第二次零改动 |
| 8 | Release `-t:Rebuild` | 0 错误且 NoWarn 无 XC0045 |
| 9 | 重启后 `health-check.ps1` | 全绿 |

---

## 6. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| certbot 报 `403 ... ADM/2.1.1` | 未备案域名被云厂商拦 80 | 本卡全程走 DNS-01，别再试 HTTP-01 |
| 改 NS 后 `dig` 还查不到 | 递归解析器负缓存 | TTL 600，等 10 分钟；用 `@ns11.xincache.com` 直查权威 |
| Cloudflare 开了橙云 | 代理模式会把流量导到 CF 边缘 | 四个 A 记录全部 DNS only |
| gRPC 报 `Unavailable` / `http2 required` | 443 块丢了 `http2`，或 location 还是 `proxy_pass` | 回看 `nginx -T`，必须是 `listen 443 ssl http2` + `grpc_pass` |
| gRPC 客户端无限 301 | 把 `return 301` 写进了 443 块 | 443 块只放 `grpc_pass` |
| Release "构建成功"但改动没生效 | 增量构建跳过 XamlC | 一律 `-t:Rebuild` 再下结论 |
| 宝塔 SSL 页显示"未部署" | 证书是 certbot 签的 | 正常，别在宝塔里重新申请 |

---

## 7. 涉及文件

```
docs/deployment/templates/nginx-grpc.conf.template   # 已存在，对齐 T3 的最终写法
docs/deployment/scripts/setup-cloud.sh               # T4
docs/deployment/scripts/setup-mobile.sh              # T4
docs/deployment/README.md                            # 更新第 4、5 节
src/ClientApp/Services/Settings/LocalBackendEndpoints.cs   # T5-1
src/eShop.AppHost/AppHost.cs                          # T5-2（注意还有别的未提交改动，只改 gatewayHosts）
src/ClientApp/ClientApp.csproj                        # T5-3 撤 NoWarn
src/ClientApp/Views/*.xaml                            # T5-3 补 x:DataType
```

服务器侧（不在仓库）：`/etc/nginx/conf.d/eshop-*.conf`、`/etc/letsencrypt/live/jieshanghui.cn/`、`/root/.secrets/cloudflare.ini`。

---

## 8. 交付

1. 按 T1–T6 分 commit（T1a 里若因缺凭据没做的部分，记进 PR 描述，不算 commit）。
2. PR 描述附第 5 节 9 条的**实际命令输出**，不是"已验证"。
3. 单独列一节「本次新增的运维动作」：证书续期现在走 DNS-01、Cloudflare Token 存哪、失效了怎么换。
4. 明确写出回滚方式：Nginx 配置、证书、站点目录各自的还原路径。

---

## 9. 不要做

- 不要为了续期去碰 80 端口、备案流程或任何"绕过拦截"的手段。
- 不要在宝塔面板里申请/续期证书。
- 不要把 5221、8080、11632 暴露到 `0.0.0.0`（frps 的 `proxyBindAddr=127.0.0.1` 是有意的）。
- 不要用 `NoWarn` 把 XC0045 再藏回去。
- 不要顺手重构无关代码，不要动 `map-mall/`。
