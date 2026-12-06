# WK-20261206-11 Pilot R1 数据与配置

- 日期：2026-12-06
- 环境：WK19 预发布 `rc-wk11-20261206`，来宾 `172.25.66.160`
- 范围：只建合成试点数据；未向真实顾客开放，未接真实支付
- 目标：让首轮小区服务、交易提醒、按上次清单、消费日历在预发布里具备可走单的数据与配置

## 已建数据

| 对象 | 值 |
| --- | --- |
| 小区 | `乳山银滩 Pilot R1`，GUID `8afb2a5e-b463-4f36-84f2-2ce43f48663d`，启用，版本 26（含已读/报名动作） |
| 团长 | `alice`，平台人员 `b6bb0c3a-ce34-4a04-98c6-2c85c7c5845f` |
| 办公点 | 乳山银滩试点服务点，09:00–18:00，Pilot R1 值班 |
| 店铺 | WK19 预发布测试店（ID 1），已归属小区，已开启库存与自提 |
| 顾客 | `pilot01`–`pilot20`，20 个合成账号；均绑定平台 person 并加入小区；`bob` 已补平台 person |
| 商品 | G01 抽纸一提（Pilot R1），ID 1，SKU `PILOT-G01-001`，¥9.90，库存 100，已上架 |
| 活动 | `Pilot R1 首场活动`，顾客可已读、报名/取消报名 |
| 配置 | `CommunityService__PilotDistrictId`、`TradeReminders__Enabled=true`、`RepeatPurchase__Enabled=true`、`RepeatPurchase__Shops__1__ProductIds=1`、`PickupReschedule__Enabled=true`、`PlatformConsumption__Enabled=true`、`PlatformConsumption__ShopIds=1` |
| 自提入口码 | 已为店铺 1 轮换生成；只保存在预发布，不写入本文 |

账号口令沿用预发布测试口令，不在此展开；`pilot01`、`pilot20` 均已实际取得 token。

## 验证

- 公共目录 `GET /api/public/mall/shops/1/catalog` 返回 1 条 G01，价格 9.90，可售 100。
- `pilot01` 登录后“我的”出现交易提醒、小区服务、查看平台消费。
- `/profile/community-service` 200：显示团长、办公点、活动；点击“标为已读”后再点“报名参加”，刷新后为“已读 · 已报名”，可取消报名。
- `/profile/trade-reminders` 200：试点可用，暂无提醒。
- `/profile?calendar=platform` 200：显示“当前仅显示试点店铺的消费；平台级日历尚未成立”，当前为空。
- API：`/api/pos-orders/consumption-calendar?month=2026-12-01` 返回 `available=true, entries=[]`；`/api/trade-reminders` 返回 `available=true, items=[]`。

## 阻塞：在线收银台未配置

Web 结算页显示“本店暂未配置在线收银台。下单仅生成待付款订单，不表示已付款”。原因是平台容器没有 `Payments:Gateway:BaseUrl`，`HostedShopCommerce` 的 `cashierConfigured` 为 false，`HasPaymentCashier` 随之为 false。

因此本轮**未跑通** S1 的“首单（沙箱支付）→ 可自提提醒 → 按上次清单复购 → 第二单 → 部分退款 → 日历可见”；也没有创建真实/模拟已付款订单。预发布 MockPay 只监听 loopback 且回调到 WebApp，不能直接作为浏览器可见的托管店在线收银台；如要跑 S1，需要先决定：

1. 用 POS 手工收款/店铺确认收款作为预发布替代，或
2. 增加一层受控的测试支付网关，或
3. 修改预发布 MockPay 的绑定与访问方式（不建议改正式代码安全边界）。

## 下一步

1. 定支付替代方案，再跑 S1/S2。
2. 造 30 天回填样单，只验复用率算法，不当作真实留存。
3. 重建当前 Windows/Android 客户端包并解决外部代理/证书。
4. 之后才做 WP5 证据矩阵、R1 报告和正式门清单。
