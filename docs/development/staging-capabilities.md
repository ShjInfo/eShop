# Staging 能力与边界

- 环境：预发布 VM `172.25.66.160`
- 入口：`https://172.25.66.160`（自签证书）
- 最近检查：2026-12-07
- 目的：明确当前 Staging 能验收什么、不能验收什么，避免把测试环境结果当成生产发布结论。

## 当前服务

```text
nginx ingress
web
identity
platform
catalog
shop-api
basket-api
ordering-api
gateway
mockpay
postgres
eventbus (RabbitMQ)
redis
```

当前测试数据：

```text
店铺 1 家
ShopApplication 1 条
平台 person 23 个
Identity 用户 27 个
店铺商品 1 个
店铺订单 1 笔
在线支付 1 笔
```

## 可以测试

| 能力 | 说明 |
| --- | --- |
| Web 登录/会话/Cookie | identity + web 实际链路 |
| 顾客个人中心/小区/交易提醒/消费日历 | pilot 数据已铺 |
| 商汇、店铺、商品、目录、搜索 | catalog + shop-api |
| 购物车/结算/待付款订单 | platform hosted commerce |
| MockPay 收银台/成功回调/已支付订单 | 已实测 |
| 原生 Android 登录/购物车/结算/MockPay | 已实测 |
| 高德底图/定位/店铺 Pin 基础显示 | 已实测底图 |
| Basket gRPC/Ordering API/Redis/RabbitMQ | 已接入 |
| seed/reset/VM checkpoint | 有脚本和基线 |
| 数据库备份恢复演练 | 已有 `restore-drill.sh`，见下 |

## 不能验收

| 项 | 原因 |
| --- | --- |
| 生产 release 代码 | Staging 镜像仍是 `rc-wk11-20261206` / `rc-android`，不是 `prod-2026.12.06` |
| 真实支付 | 只有 MockPay，没有支付宝/微信/银联、真实退款/对账/结算 |
| 真实公网入口 | 只有内网 IP + 自签证书，没有正式域名/DNS/公网证书/frpc |
| 真实短信/邮件/微信登录 | 未接第三方渠道 |
| 应用商店/正式自更新 | 当前是 Debug APK；没有商店分发、正式签名升级通道 |
| 推送通知 | 未接推送服务 |
| 多租户/多店规模 | 1 店、1 商品、1 订单、27 用户 |
| 并发/性能/容量 | 单 VM、单 PostgreSQL/Redis/RabbitMQ，无压测 |
| 真实商家入驻审批 | ShopApplication 是合成数据 |
| 生产备份异机恢复 | 无独立灾备机；当前只做同宿主临时容器恢复演练 |
| WAF/云防火墙/外部告警/APM | 未接 |
| 真实移动网络/弱网 | 手机测试依赖 USB reverse |

## 2026-12-07 已补：恢复演练

脚本：`deploy/preprod/restore-drill.sh`

执行结果：

```text
backup=/tmp/preprod-restore-drill-20261206-180150.sql bytes=158609756
shops=1
persons=23
shop_applications=1
products=1
orders=1
payments=1
identity_users=27
RESTORE_DRILL_OK
```

备份副本已拉回宿主：

```text
E:\eShop-Data\staging-backups\preprod-restore-drill-20261206-180150.sql
```

该演练验证：`pg_dumpall` 能在临时 PostgreSQL 容器恢复平台库、店铺库、身份库，核心计数一致。  
仍不覆盖：异机恢复、生产 DNS/证书切换、恢复后 Web/支付全链路冒烟。

## 下一阶段优先级

1. 从 `prod-2026.12.06` 构建独立 Staging 镜像组，不覆盖当前 pilot lane。
2. 接真实支付沙箱：成功/失败/取消/超时/重复回调/部分退款/对账。
3. 独立测试域名 + 正式证书 + 真实移动网络入口。
4. 3–5 家店铺、跨店购物车、库存竞争、并发下单和压测。
5. 异机恢复演练 + 外部告警/日志留存/接口耗时。

## 2026-12-07 追加：release 对齐 lane

已在同一预发布 VM 建立独立项目 `eshop-release-staging`，不覆盖原 pilot lane：

```text
HTTPS 8444
Basket 5222
MockPay 5681
```

镜像全部从 `D:\eShop-Releases\prod-2026.12.06` 发布并构建：

```text
identity / platformadmin / catalog / webapp / platformgateway
shop / basket / ordering
```

已通过：

```text
gateway/health                              200
identity discovery                          200
platform-admin-api/health                   200
release seed bob 登录                        200
/api/shops/directory 带 token                200，空列表
```

配置与启动说明见 `deploy/staging-release/README.md`。

当前 lane 仍是空数据：没有 pilot 小区/店铺/商品/订单，`/api/shop` 500 是空数据导致。下一步是初始化店铺 schema + pilot 数据，再建独立 APK 指向 8444/5222/5681。

## 2026-12-07 02:25 · release lane 已铺 pilot 数据

- 用 `ShopHost.Runtime --initialize` 初始化 `wk19_shop_0000000001`，schema version 100。
- 铺入 20 个 pilot 账号、20 个平台 person、`Release Staging Shop`、G01 商品（9.90，库存 100）。
- release lane API 验证：
  - `/api/shop` 200
  - `/api/shops/directory` 200，返回 1 家店
  - `/api/hosted-shops/1/commerce/cart` 200，空车
- 原生 APK 已改为指向 release lane：
  - Identity/Api/OrderPortal `https://localhost:8444`
  - Basket `http://localhost:5222`
  - 已安装启动，日志显示高德地图中心为乳山 `36.849,121.739`，无 Google Play。
- 当前购物车 `hasPaymentCashier=false`，因为 release lane 的店铺 write state/库存收银台尚未初始化；结算/支付链路未跑。

## 仍在 release lane 待补

1. 店铺写模式/在线收银台初始化，跑购物车→结算→MockPay。
2. 独立 release lane APK 已完成；需要登录 `pilot01` 做原生 UI 验收。
3. 真实支付、公网测试域名、正式证书仍不在此 lane。

## 2026-12-07 02:26 · release lane 进一步验证

- 开启 `ShopInstance.writemode=0`、`inventoryenabled=true` 后，购物车接口返回 `hasPaymentCashier=true`。
- 通过 API 把 G01 加入购物车，`PUT /api/hosted-shops/1/commerce/cart` 返回 200，金额 9.90。
- `POST /api/hosted-shops/1/commerce/checkout` 返回 200，创建待付款订单：
  `SEC6DA55A1B1D4BFFB7E2844991CDC7A7`，状态 1/0，金额 9.90。
- `/api/hosted-shops/1/commerce/orders` 返回该待付款订单。
- 但订单 `payUrl` 为空：platform 日志显示 `Payment gateway unavailable`。MockPay 在 release lane 的 5681 端口发布后宿主机不可达（guest 内监听 172.25.66.160:5681，宿主连接失败），所以 release lane 的 MockPay 收银台尚未接通。
- 原生 APK 已指向 release lane 的 8444/5222，能启动并加载乳山高德地图；native 登录/购物车 UI 还待最终验收。

结论：release lane 已能验证 release 代码、登录、目录、购物车和待付款订单；**支付收银台仍被 MockPay 端口暴露阻塞**。

## 2026-12-07 03:45 · release lane 支付已通

MockPay 5681 不通的原因：platform 重建后，`mockpay` 仍连接旧 platform 容器的网络命名空间（`container:<old-id>`），导致 5681 监听存在但后端不可达。

修复：

```bash
docker compose --env-file .env up -d --force-recreate mockpay
```

之后宿主机 `http://localhost:5681/admin` 返回 200。

release lane 实测：

```text
订单 S809C292762BC4D13A56609A071F26B8E
购物车 1 件 G01，9.90
MockPay payUrl = http://localhost:5681/pay/de3085dd...
确认后 MockPay status=paid
platformStatus=Applied
订单 orderStatus=2 / paymentStatus=2
```

至此 release lane 已覆盖：登录、店铺、商品、购物车、checkout、MockPay、支付回调、已支付订单。原生 APK 指向 8444/5222，已安装并能加载高德乳山地图；原生 UI 登录/支付仍待最终点验。

## 2026-12-07 03:46 · release lane 原生支付通过

- release lane APK 使用 `pilot01` 在原生 App 登录成功。
- 商汇显示 `Release Staging Shop` 和 G01 `¥9.90`。
- 加入购物车、结算、填写收货信息、提交订单成功。
- 原生收银台打开 `http://localhost:5681/pay/...`，点 Success 后：
  - MockPay status=`paid`
  - 订单 `SB16BC179E32C4C64B9F5F664E7A5FBB2`
  - `orderStatus=2`、`paymentStatus=2`
- 截图：
  - [release lane 登录](../../artifacts/release-native-login4.png)
  - [release lane 购物车](../../artifacts/release-native-cart2.png)
  - [release lane MockPay 已支付](../../artifacts/release-native-paid.png)

release lane 的原生登录→商汇→购物车→结算→MockPay→已支付链路已完整验证。

## 2026-12-07 04:35 · 多店和并发竞争

通过 `deploy/staging-release/seed-multishop.sh` 在 release lane 增加：

```text
Release Staging Shop（店 1）
Release Shop 2（店 2，owner pilot01）
Release Shop 3（店 3，owner pilot02）
G02 / G03 商品
```

验证：

- `/api/shops/directory` 返回 3 家店；
- 店 2/3 的 `/api/shop` 均 200。

并发库存竞争：

```text
店 2 G02 库存设为 1
pilot02、pilot03 各加购 1 件
两个 checkout 并发
结果：一个 200，一个 409
订单：S073975EAF9BD48A4A6215CCEE9B9CCEA
库存：0，未超卖
```

测试后库存已恢复 100。

### release 代码缺少小区 schema

release lane 的 `platformdb` 没有 community/district 表；不是配置漏填，而是 `prod-2026.12.06` 不包含当前 WK-10/WP3 的小区/留存代码。  
所以 release lane 首页“平台小区未配置”无法仅靠环境变量修复；要测小区能力，必须把对应代码纳入新的 release。

## WK-20261207-23 预发布登录 504 排查与修复

**现象**：`https://172.25.66.160/` 首页正常，点登录后浏览器 60 秒转圈，nginx 返回 `504 Gateway Time-out`（`X-eShop-Environment: preprod`）。同一时刻 `https://172.25.66.160:8444/user/login` 立即 500。

**来宾访问方式**（本轮核实）：Hyper-V 来宾 `eshop-preprod-wk19`，运维账号 `wk19ops`，**公钥登录**（私钥为本机 `G:\eShop-Preprod-WK19\operator`，公钥登记在 cloud-init `user-data` 的 `ssh_authorized_keys`）；`G:\eShop-Preprod-WK19\user-data` 另记有该账号与 `ssh_pwauth`/密码设定，`guest-ip.txt` 记来宾 IPv4。密码不是登录方式，本轮未使用。

**根因**：`deploy/preprod/compose.yml` 让数据库与支付模拟器加入别的容器命名空间：

```yaml
postgres:
  network_mode: service:web      # 只有回环数据库端点，租赁沙箱需要
mockpay:
  network_mode: service:platform
```

`web` 在 12-07 12:38 换镜像（`eshop-wk19-web:rc-wk22-20261207`）被重建，而 `postgres` 仍挂在上一个 `web` 容器的命名空间里。于是：

1. `identity` 按 `Host=web` 连库，指到了新 web 容器，5432 没有监听 → 每次查询失败；
2. 登录挑战的 PAR 请求因此拿不到响应，网页端 HttpClient 60 秒超时；
3. nginx 默认 `proxy_read_timeout` 60 秒，把超时变成 504；
4. 同一原因让 `platform` 也连不上库，首页出现 `mall/products`、`festivals/public` 连续 500。

**处置**（在来宾执行，未改仓库代码，未改镜像）：

```bash
cd /home/wk19ops/deployment
export PREPROD_IP=172.25.66.160
export RELEASE=$(docker inspect -f '{{.Config.Image}}' eshop-wk19-preprod-web-1 | cut -d: -f2)
export ATTACHMENT_CERT=$(docker exec eshop-wk19-preprod-web-1 printenv ServiceAgreementPreview__RentalSandbox__CertificateThumbprint)
docker compose up -d --force-recreate postgres
```

`RELEASE`、`PREPROD_IP`、`ATTACHMENT_CERT` 不在 `.env` 里，直接 `docker compose up` 会因插值缺值报错，必须补上。

**验收**：

- `web` 容器内 `127.0.0.1:5432` 可连，`pg_isready` 接受连接；
- `https://172.25.66.160/user/login` 由 504 变为 **302**（0.1 秒），跟到 `https://172.25.66.160/identity/Account/Login` 返回 200，标题「街商汇 \| 身份验证」；
- `identity` 日志出现 `Showing login: User is not authenticated` 与 `PushedAuthorizationRequests` 查询成功；
- 修复后 3 分钟内 `web` 日志中 platform 500 计数为 0（修复前连续出现）。

**遗留**：

1. `network_mode: service:web` 结构下，只要重建 `web`（换镜像、改环境）就会把 `postgres` 变成孤儿。建议后续把数据库改为独立网络 + 租赁沙箱单独实例，或在换 `web` 时固定执行 `docker compose up -d --force-recreate web postgres`（web 先、postgres 后）。
2. **8444 release lane 仍不可登录**：其 `server.crt` 是 `ca.crt` 签发的叶证书（`CA:FALSE`），而 `web` 的 `SSL_CERT_FILE=/wk19-https/server.crt` 指到叶证书，容器构建信任链失败报 `PartialChain`，登录直接 500。修法是把 `/home/wk19ops/release-staging/tls/ca.crt` 挂进 web 并把 `SSL_CERT_FILE` 指向它；重建 web 时需按上面的顺序一并重建 postgres。443 lane 的 `server.crt` 自带 `CA:TRUE`，所以那条没有这个问题。
3. 两套 lane 都是 `ASPNETCORE_ENVIRONMENT: Development`，出错时把完整堆栈和服务器路径返回浏览器；对外演示前应收成 Production。