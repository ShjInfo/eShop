# 任务卡：证书续期切到 DNS-01（泛域名）+ 购物车 gRPC 入口上线

> ## ⏸ 本卡已搁置（2026-11-18 06:33）
>
> **华为云侧出现阻塞，用户已提交工单，处理中。本卡暂停执行，不要开始 T1**——现在动手只会重复撞同一堵墙。
>
> - **工单**：（待用户补工单号与提交时间）
>
> - **恢复条件**：工单处理完毕、华为云侧阻塞解除。
> - **恢复时先核对现状**：`status.md` 第四节 + 一遍 443 链路（`curl -sk https://jieshanghui.cn/gateway/health`、`https://m.jieshanghui.cn/...`），
>   确认服务器可达、frp 隧道在线，再按 T1 开始。
> - **时间底线**：现有证书 **2027-02-15** 到期，距搁置日约 **89 天**；建议不晚于 **2027-01-15** 恢复，留 30 天缓冲。
> - **搁置期间不要做**：不要试图改 DNS 验证方式、不要去动 80 端口、不要在宝塔里手工签证书。

> 交给编程工具执行。本卡自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　服务器：`root@1.94.227.232`（已配公钥）
> 前置：Cloudflare 已接管 DNS，API Token 已生成并验证可用

---

## 1. 现状快照（2026-11-17 23:55 实测，不要重复验证）

| 项 | 状态 |
|---|---|
| 域名 NS | 已迁 `doug.ns.cloudflare.com` / `zainab.ns.cloudflare.com`，阿里 DNS 与 Google 均已生效 |
| DNS 记录 | `@` / `www` / `m` / `grpc` 四条 A → `1.94.227.232`，**全部 DNS only（灰云）** |
| 云服务器 | 华为云北京四，Ubuntu 24.04，**Nginx 1.24.0**，frps 0.61.1（systemd），宝塔面板 8888 |
| 现有证书 | `/etc/letsencrypt/live/jieshanghui.cn/`（仅主域）与 `/etc/letsencrypt/live/m.jieshanghui.cn/`，均 Let's Encrypt，**2027-02-15 到期** |
| 签发方式 | `certbot --nginx`，**HTTP-01**；`certbot.timer` 每日 07:34 续期 |
| 80 端口 | 未备案被云厂商拦截，外部访问返回 `403` + `Server: ADM/2.1.1`，**HTTP-01 已不可用** |
| 443 端口 | 正常；`/gateway/health` 200、OIDC 发现 200、`authorize` 302（登录已通） |
| frp | 三条隧道 8080 / 11632 / **5221** 均已通，`frp.log` 有 `basket-grpc start proxy success` |
| gRPC 站点 | **不存在**。`grpc.jieshanghui.cn` 解析得到，但 443 上没有对应 server 块 |

**核心问题**：证书 90 天后到期且续期通道（HTTP-01）已废。本卡把验证方式换成 DNS-01，
顺带用同一张泛域名证书解决 gRPC 入口。

---

## 2. 目标（全部满足才算完成）

1. 签发泛域名证书 `*.jieshanghui.cn` + `jieshanghui.cn`，走 DNS-01，`certbot renew --dry-run` 通过。
2. 三个站点（`jieshanghui.cn`、`m.`、`grpc.`）统一使用这张泛域名证书，SAN 覆盖无误。
3. `grpc.jieshanghui.cn:443` 可用：`grpc_pass grpc://127.0.0.1:5221`、ALPN 协商出 `h2`。
4. App 真机加购/改数量/删除全部成功，抓不到 `Unavailable`。
5. 续期链路自证：renewal 配置里 authenticator 是 `dns-cloudflare`，且一次强制续期演练成功。

---

## 3. 约束与禁区

- **Token 不进仓库、不进 PR、不贴聊天记录**；只写服务器 `/root/.secrets/cloudflare.ini`，`chmod 600`。
- **不要再用 HTTP-01**，不要为验证去动 80 端口或做任何绕过未备案拦截的手段。
- **不要在宝塔面板里申请/续期证书**：宝塔只认自己签的，会改写 Nginx 指向，与 certbot 脱节。
- 保留 `GatewayExtensions.cs` 里「PublicUrl 必须无路径 HTTPS」的校验。
- 每次改动前备份：`cp -a /etc/nginx /root/nginx-backup-$(date +%F-%H%M)`、
  `tar czf /root/letsencrypt-backup-$(date +%F).tgz /etc/letsencrypt`。
- 不重启整机，只用 `nginx -s reload`、`systemctl restart|reload 单个单元`。
- 一个任务一个 commit，提交信息中文，附**实际命令输出**。

---

## 4. 任务清单

### T1　装 DNS 插件、落 Token

Token 由用户提供。**注意：2026-11-18 那张旧 Token 已被用户 Roll 作废**，恢复本卡时用当前有效的那张，
并在动手前先确认：`curl -s -H "Authorization: Bearer <Token>" https://api.cloudflare.com/client/v4/user/tokens/verify`
返回 `"status":"active"`。权限要求不变：`Edit zone DNS` 模板、`Zone.DNS:Edit`、限定 `jieshanghui.cn`。

```bash
apt-get update && apt-get install -y python3-certbot-dns-cloudflare
mkdir -p /root/.secrets && chmod 700 /root/.secrets
cat > /root/.secrets/cloudflare.ini <<'EOF'
dns_cloudflare_api_token = <用户提供的 Token>
EOF
chmod 600 /root/.secrets/cloudflare.ini
certbot plugins | grep -i cloudflare     # 期望能看到 dns-cloudflare
```

先自检一次连通（不签发）：

```bash
certbot certonly --dns-cloudflare \
  --dns-cloudflare-credentials /root/.secrets/cloudflare.ini \
  --dns-cloudflare-propagation-seconds 60 \
  -d '*.jieshanghui.cn' -d 'jieshanghui.cn' \
  --cert-name jieshanghui.cn \
  --non-interactive --agree-tos -m admin@jieshanghui.cn --dry-run
```

**注意**：用 `--cert-name jieshanghui.cn` 复用现有证书谱系，`/etc/letsencrypt/live/jieshanghui.cn/`
路径不变，Nginx 配置可以先不动。dry-run 通过再执行下面这条（去掉 `--dry-run`）。

### T2　签发泛域名证书

```bash
certbot certonly --dns-cloudflare \
  --dns-cloudflare-credentials /root/.secrets/cloudflare.ini \
  --dns-cloudflare-propagation-seconds 60 \
  -d '*.jieshanghui.cn' -d 'jieshanghui.cn' \
  --cert-name jieshanghui.cn \
  --non-interactive --agree-tos -m admin@jieshanghui.cn
```

验收：

```bash
certbot certificates | grep -A6 'Certificate Name: jieshanghui.cn'   # SAN 含 *.jieshanghui.cn
openssl x509 -in /etc/letsencrypt/live/jieshanghui.cn/fullchain.pem -noout -ext subjectAltName
grep -E 'authenticator|installer' /etc/letsencrypt/renewal/jieshanghui.cn.conf   # 应为 dns-cloudflare / None
```

> `installer` 变成 `None` 是正常的——DNS 插件不接管 Nginx。站点配置的证书路径不变，所以不需要 certbot 安装。

### T3　三个站点统一用泛域名证书

1. `m.jieshanghui.cn` 站点当前的 `ssl_certificate` 指向 `/etc/letsencrypt/live/m.jieshanghui.cn/`，
   改成 `/etc/letsencrypt/live/jieshanghui.cn/fullchain.pem` 与 `privkey.pem`；
2. 确认 `jieshanghui.cn` 站点本来就指向这个谱系，无需修改；
3. `nginx -t && nginx -s reload`；
4. 验证通过后再处理旧证书：先 `tar` 备份 `/etc/letsencrypt`，再
   `certbot delete --cert-name m.jieshanghui.cn`（可选，保留也不影响）。

验收（三个名字逐一验，subject 都是 `CN=jieshanghui.cn` 属正常，关键是 SAN 覆盖）：

```bash
for h in jieshanghui.cn www.jieshanghui.cn m.jieshanghui.cn grpc.jieshanghui.cn; do
  echo "== $h"
  openssl s_client -connect 127.0.0.1:443 -servername $h </dev/null 2>/dev/null \
    | openssl x509 -noout -subject -enddate -ext subjectAltName
done
```

### T4　启用 gRPC 站点

新建 `/etc/nginx/conf.d/eshop-grpc-public.conf`（若站点目录规范是 `sites-available`，按现网习惯放并建软链）：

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

要点：

- Nginx 1.24 **只认** `listen 443 ssl http2;` 这种写法（`http2 on;` 要 1.25.1+）；
- gRPC 不能和 HTTP 站点挤在同一个 443 server 块里；
- 确认没有别的 `default_server` 抢 443：`nginx -T | grep -n default_server`。

验收（三条都要过）：

```bash
nginx -t && nginx -s reload
nginx -T | sed -n '/server_name grpc.jieshanghui.cn/,/^}/p'   # 看到 grpc_pass 与 http2
curl -sk --http2 -o /dev/null -w '%{http_version} %{http_code}\n' https://grpc.jieshanghui.cn/   # 必须是 2
openssl s_client -connect 127.0.0.1:443 -servername grpc.jieshanghui.cn -alpn h2 </dev/null 2>/dev/null | grep ALPN
```

### T5　续期链路自证

```bash
certbot renew --dry-run                       # 必须成功，日志里能看到 dns-01 相关输出，不应出现 http-01
systemctl list-timers | grep certbot          # certbot.timer 仍在，下次触发时间正常
```

再补一次「真实续期演练」，确认拿到新证书后 Nginx 会自动加载：

```bash
certbot renew --force-renewal --cert-name jieshanghui.cn
nginx -t && nginx -s reload
```

> 若 certbot 的 deploy hook 未配置，renew 之后不会自动 reload。建议加一个：
> `/etc/letsencrypt/renewal-hooks/deploy/reload-nginx.sh`，内容 `#!/bin/sh` + `nginx -s reload`，
> `chmod +x`。加了之后把 `--force-renewal` 再跑一次，确认 hook 生效。

### T6　文档

- `docs/deployment/README.md` 第 4 节：把「证书走 HTTP-01」改成 DNS-01 现状，写清 Token 存放位置与轮换方法；
- 记录本次签发时间、到期时间、renewal 配置路径；
- 新增一节「证书续期失败会怎样」：续期失败无告警，90 天后全站 HTTPS 失效，
  必须人工定期 `certbot certificates` 检查。

---

## 5. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | `certbot certificates` | 泛域名证书，SAN 含 `*.jieshanghui.cn` |
| 2 | `certbot renew --dry-run` | 成功，无 http-01 |
| 3 | renewal 配置 | `authenticator = dns-cloudflare` |
| 4 | 四个名字的证书 | 均覆盖，无告警 |
| 5 | `curl --http2 https://grpc.jieshanghui.cn/` | `%{http_version}` = 2 |
| 6 | `openssl ... -alpn h2` | `ALPN protocol: h2` |
| 7 | App 加购/改量/删除 | 全部成功，无 `Unavailable` |
| 8 | `certbot.timer` | 仍启用，下次触发正常 |
| 9 | 仓库 | Token 未出现在 git 历史与 PR 中 |

---

## 6. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| dry-run 报 `NXDOMAIN` / `Timeout` | `_acme-challenge` TXT 传播未完成 | `--dns-cloudflare-propagation-seconds 60`，必要时加到 120 |
| 签完 Nginx 还是旧证书 | 没 reload，或路径仍指向 `live/m.jieshanghui.cn/` | `nginx -s reload`；核对 `ssl_certificate` 路径 |
| gRPC 报 `Unavailable` / `http2 required` | 443 块丢了 `http2`，或 location 还是 `proxy_pass` | `nginx -T` 回看，必须 `listen 443 ssl http2` + `grpc_pass` |
| 浏览器访问 grpc 域名拿到错证书 | 443 上没有匹配的 server 块，落到默认站 | 本卡 T4 完成后才正常，完成前不要对外发这个地址 |
| `authorize` 又变 500 | Identity 的 `UserInteraction` 配置被改回去 | 见 `status.md` 与提交 `d1b6676`：`LoginUrl` / `LoginReturnUrlParameter` 两行不能删 |
| 续期成功但站点仍是旧证书 | 缺 deploy hook | 加 `renewal-hooks/deploy/reload-nginx.sh` |
| Token 过期/被 Roll | 手动吊销或到期 | 换 ini 里的值，重新 `certbot renew --force-renewal` |

---

## 7. 涉及文件

```
服务器：
  /opt/frp/frps.toml                          # 不动
  /etc/nginx/conf.d/eshop-grpc-public.conf    # 新增
  /etc/nginx/sites-available/{gateway,mobile} # 改 ssl_certificate 路径
  /etc/letsencrypt/live/jieshanghui.cn/       # 泛域名证书
  /root/.secrets/cloudflare.ini               # Token，chmod 600
  /etc/letsencrypt/renewal-hooks/deploy/reload-nginx.sh   # 新增（推荐）

仓库：
  docs/deployment/README.md                   # T6
```

---

## 8. 交付

1. 按 T1–T6 分 commit（服务器操作记进 PR 描述，不算 commit）。
2. PR 描述附第 5 节 9 条的**实际输出**，不接受"已验证"。
3. 单独列一节「新增的运维动作」：DNS-01 续期机制、Token 存哪、怎么轮换、续期失败怎么发现。
4. 明确回滚：Nginx 配置从 `/root/nginx-backup-*` 还原；证书从 `/root/letsencrypt-backup-*.tgz` 还原；
   删除 `conf.d/eshop-grpc-public.conf` 即撤销 gRPC 入口。

---

## 9. 不要做

- 不要为了验证去碰 80 端口、备案流程或任何"绕过拦截"的手段。
- 不要在宝塔面板里申请/续期证书。
- 不要把 5221、8080、11632 暴露到 `0.0.0.0`（frps 的 `proxyBindAddr=127.0.0.1` 是有意的）。
- 不要把 Token、证书私钥写进仓库或 PR。
- 不要顺手重构无关代码，不要动 `map-mall/`。
