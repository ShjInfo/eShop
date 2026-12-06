# WK-20261206-11 预发布重建与部署记录

- 日期：2026-12-06
- 环境：Hyper-V `eShop-Preprod-WK19`，来宾 `eshop-preprod-wk19`
- 发布标识：`rc-wk11-20261206`
- 源码范围：HEAD `d95024be` + 工作区未提交的 WK-20261206-10 消费日历与 WP3 试点范围/文案改动
- 边界：只动预发布；未改生产、未接真实支付、未配置正式试点数据

## 变更

| 项 | 实际 |
| --- | --- |
| 检查点 | `Before-WK11-20261206`（离线标准检查点；运行态生产检查点创建失败后先停机再创建） |
| 来宾 IP | 由 `172.25.68.241` 变为 `172.25.66.160`（Default Switch 重启后重新分配） |
| 证书 | 按新 IP 重签，SAN `IP:172.25.66.160`，有效期至 2027-01-20；宿主机 `server.crt`、`guest-ip.txt` 已同步 |
| 发布包 | `G:\eShop-Preprod-WK19\publish-wk11` / `publish-wk11.tgz`，六个 Linux x64 服务 |
| 镜像 | platform `4eff12f3b9c9`、identity `326538331fe2`、gateway `0e70da6ffe9d`、web `39446905de17`、mockpay `bdc6d5c43359`、catalog `26b347639873` |
| 入口 | `https://172.25.66.160`，9 个 Compose 服务全部 Up；health、identity discovery 均 200 |
| 数据库 | 店铺库 `wk19_shop_0000000001` 由迁移 69 补到 101，包含 `SourcePurgedAt` 与 `OnlineStockPayment.IsSimulated`；平台库正常启动 |

## 部署中发现并修复

1. **证书未随 IP 重签**：原 `start.sh` 的证书判断没有拦住旧 SAN，健康检查 `--cacert` 失败。已改为检查 `subjectAltName` 是否包含当前 IP，并重签、重启 ingress 后通过。
2. **网关未路由新 API**：预发布 Nginx 只把 `/api/platform`、`/api/hosted-shops`、`/api/shops` 转到网关，新增的 `/api/community-captains`、`/api/trade-reminders`、`/api/pos-orders` 落到 WebApp 返回 404。已把这三类前缀加入网关路由，现均返回 401（需登录），说明路由已存在。
3. **店铺库 schema 落后**：店铺库只到 69，新平台代码的 `SourcePurgedAt` 查询报 42703。使用一次性 `ShopSchemaMigrator` 工具在 web 容器内补到 101；补后平台健康日志不再出现该列错误。
4. **备份任务告警**：平台日志仍有“自动备份／外部副本同步 Win32Exception”，属于预发布未配置外部备份目标，不影响本次启动。

## 验证

- `GET /health` 200；`GET /identity/.well-known/openid-configuration` 200。
- 新端点未登录均 401：`/api/community-captains/customer-service`、`/api/trade-reminders`、`/api/pos-orders/consumption-calendar`、`/api/pos-orders`、`/api/shops/directory`。
- Web 登录 `bob` 后“我的”出现“交易提醒”和“本小区服务”入口；`/profile/trade-reminders` 200，显示“当前账号暂无可查看的试点交易提醒”。
- `/profile/community-service` 返回 403“平台人员已停用或不存在”，原因是 `bob` 只有 Identity 账号、没有 `dbo.person` 记录；这是试点数据缺口，不是新代码路由问题。
- 截图：[登录页](../../artifacts/preprod-inspect/01-login.png)、[部署后顾客概览](../../artifacts/preprod-inspect/05-bob-profile-wk11.png)、[交易提醒空态](../../artifacts/preprod-inspect/06-trade-wk11.png)、[小区服务 403](../../artifacts/preprod-inspect/06-community-wk11.png)。

## 回退

- VM 检查点：`Before-WK11-20261206`（停机创建，回退需短暂停机）。
- 旧发布目录：`/home/wk19ops/deployment/publish-wk20-hotfix-r2`；旧镜像标签 `wk20-hotfix-r2` 仍在。
- 回退步骤：恢复旧 `publish` 与 `release.env`（旧 IP/证书），`docker compose --env-file .env --env-file release.env up -d --wait`；如网络/证书变化，按旧 IP 重签或从检查点恢复。

## 尚未完成

- Pilot R1 数据：小区 0、团长未建、20–30 个合成顾客未建、G01 商品/库存/30 天样单未建。
- 试点配置：`CommunityService__PilotDistrictId`、`TradeReminders__Enabled`、`RepeatPurchase__Enabled`、`PickupReschedule__Enabled`、`PlatformConsumption__Enabled`/`ShopIds` 均未设置。
- 客户端：Windows/Android 当前代码包未重建；外部设备仍需代理或端口转发；自签证书需客户端信任。
- 本轮只验证“预发布已运行当前代码”，不构成 Pilot R1 或正式试点验收。
