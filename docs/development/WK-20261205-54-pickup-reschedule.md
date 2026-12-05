# WK-20261205-54 首轮自提改期

在主仓 D:\netmaui\eShop 接续 WK-20261205-53。普通扫码自提和 G08–G11 固定时段餐饮自提共用同单改期记录。店主提议，顾客在本人原单确认或保留原安排。实施提交为 63586b1e。

## 实施与范围

- 在 WebApp「经营 → 订单与待发货」按自提订单交易编号进入。Windows、Android 从交易提醒或本人店铺订单查看，WebApp 从提醒或订单详情查看。
- 原时段、新时段、提出及决定记录保存在迁移 0100 新增的店铺数据库表。提议保留原安排。确认与履约时段写入同一事务，同一决定重试时返回已保存结果，相反决定被拦截。
- 普通单原时段采用付款后到提货码到期的窗口。确认后 POS 按新时间校验预览、核销及过期处理。固定时段餐饮更新订单明细时段和履约截止时间，保留原报价，重新核对容量及是否已出餐。
- 新时段限七天内，普通自提最长 24 小时，餐饮维持原时长。配置了营业时间时须覆盖完整新时段。付款、价格和商品数量沿用原单。
- 平台和 WebApp 使用 PickupReschedule__Enabled 开关，默认关闭。沿用 CommunityService__PilotDistrictId、TradeReminders__Enabled 和 LocalCommerce__HotDishCapacity。正式环境未部署。

## 隔离验证

Windows 原生和 Android 模拟器使用实际顾客页面和隔离响应，各用普通自提与餐饮两个样单。WebApp 使用实际 SSR 表单。平台层另用 PostgreSQL 和 MockPay 验证持久化、真实路由和 POS 行为。

| 样单或环境 | 核对内容 | 本机凭据 |
| --- | --- | --- |
| Windows | 两笔独立订单从站内提醒进入，显示原新时段。确认后原单更新并回查提醒，换号清除原订单。 | windows/ 中的 5 张截图和通过标记 |
| Android | x86_64 模拟器独立包通过相同的两类样单。冷启动超时后用预编译重试，已复核确认前后截图。 | android-emulator/ 中的 5 张截图和通过标记 |
| WebApp | 两类独立顾客样单均从提醒进入本人订单，核对原新时段并确认。另验店主使用当前经营店铺及店铺时区提议改期。专项和相关回归 29 项通过。 | web-pickup-final.trx |
| 普通自提 PostgreSQL / POS | 提议期间旧窗口可预览。顾客确认后改用新窗口，提前预览和核销均被拒绝。外账号不能确认，重试只生成一条成功提醒。 | platform-pickup-final.trx、hosted-pickup-pos.trx。POS 订单 79a3f038-4da0-4f25-ab42-428dffbf48b5，改期 e1c014ae-a1a8-435f-9567-fea3440fd771 |
| 固定时段 G08 PostgreSQL | 确认时容量耗尽会拦截，原档期保留。容量恢复后确认更新。旧时段无法登记出餐，新时段完成出餐和自提。 | platform-pickup-final.trx。订单 0b56bb1c-02ba-4b63-8e50-5a934fa4bfa0，改期 48b3bfee-45a8-4a0c-8e34-aa58a7bb60d7 |

平台专项和相关回归 12 项通过，见 platform-pickup-regression.trx。实际 MockPay 与 POS 走单 1 项通过。这些样单不计入真实顾客复购统计。

凭据保存在 artifacts/acceptance/WK-20261205-54。正式试点类目和真实支付退款联验仍跟踪 WK-20261205-30、WK-20261203-35。消费日历、签到和券包暂缓。
