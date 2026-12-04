# S24 四次园艺养护三端走单

工作编号 WK-20261205-01。主仓 `D:\netmaui\eShop`。本轮在隔离 PostgreSQL、测试店铺和 MockPay 中演练。三端从隔离商汇方卡进入详情、确认报价并创建订单，付款、改期、验收及退回未用次数由自动化用对应身份调用实际接口。每笔在同一模拟时钟上独立重放预约时间。

## 示例主图

用内置图像生成制作 [园艺养护主图](../../src/WebApp/wwwroot/images/demo-garden-maintenance.png)，从模板图集加入草稿并手动设为主图。SHA-256 为 `2f780ee6fcc5252f266b862328bf27ab6975a99f2635346c8fde7cccafd07ae6`。

> Square photorealistic local garden maintenance marketplace cover. A gardener wearing simple work gloves pruning an ornamental shrub in a compact tidy residential courtyard, green leaves and simple terracotta pots, pruning shears visible beside the shrub, the gardener is framed from shoulders down, soft early daylight. Clear focused central composition readable at square thumbnail. No visible faces, signs, logos, address, or readable text.

## 套餐与履约

样例套餐 ¥399.99，有效期 10 天，共四次、每次 45 分钟。原第 1、2、3 次各分摊 ¥99.99，原第 4 次 ¥100.02。报价详情显示每次预约、对应分摊、改期确认和到期退款规则，分摊跟随原服务明细，即使改期改变履约先后顺序。

三笔下单付款后把店铺草稿改为 ¥888.00，原订单仍为 ¥399.99。商家提出把原第 3 次改到原第 4 次之后，客户确认前保留原档期。超期、档期重叠和他人代确认均被拒绝。确认后只更新预约时间，原档期签到被拦截，原第 3 次仍分摊 ¥99.99，尾差仍在原第 4 次。

每笔只完成原第 1 次和改期后的原第 3 次，共结算 ¥199.98。到场和作业分别留编号，服务满 45 分钟方可提交报告。重复报告被拒，客户并发确认同一次只产生一笔履约入账。到期前结算被拦截，原付款累计退款为 ¥0。到期后原第 2、4 次分摊 ¥99.99 和 ¥100.02，共 ¥200.01 从原付款退回。并发提交和到账后重试均沿用同一退款号，店铺账和 MockPay 退款金额一致。

## 订单和凭据

| 端 | 主订单 | 原 MockPay 付款 | 退款号 |
| --- | --- | --- | --- |
| Web | `dfaba2a3-0e63-4274-bf8e-03cc1ced9045` | `d40d6fc2-21c9-45ff-a6ce-b17096bc0931` | `e7aa28e5-d04b-45fa-9eaa-c51c70e489ab` |
| Windows | `72a7232e-a1ca-4107-aed2-024d346fd37c` | `dd6a5a91-38ba-4d43-9464-3630657d6baf` | `cd6e4430-314d-45fa-8a40-6cadbd6f2d18` |
| Android | `31d4a5ea-3753-4e9c-a572-c212662853e2` | `c04fe286-419a-4340-855a-a47584f64416` | `9ef43ddd-b76e-4273-b2e2-479547c079a9` |

源码提交 `dbc27be0`。本机验收目录 `artifacts/acceptance/WK-20261205-01/S24`，每端四张截图及逐笔下单、原约档期、改期决定、验收、分摊、原付款与退款凭据。Windows 使用隔离验收构建，Android 使用模拟器。正式店铺未上架，提前解约退款和正式端履约界面的联验待办。

三端验收用例通过，S24 独立后台和 S21 上门照护回归都通过。后台回归报告保存为本任务归档中的 `garden-regression.trx`。隔离数据库、隧道及启动器已关闭，原预发布无需重启。

## WK-20261205-05 到期前争议与原路退款

沿用店铺模板和成交价 ¥399.99，在本机托管业务 API、Hyper-V 内独立 PostgreSQL 和 MockPay 中建立新样单。测试时钟推进档期和到期点。客户、商家和平台复核员各用自己的隔离身份。

- 按原成交锁定 ¥99.99、¥99.99、¥99.99、¥100.02。第 3 次改期后仍为 ¥99.99。第 1、3 次分别记录交接、作业、报告和客户验收，确认两次合计入账 ¥199.98。第 2、4 次未履约。
- 客户在到期前发起争议。到期前和到期后均保留待处理预收 ¥200.01。到期后买家请求普通结算返回 HTTP 409。平台退款请求数和原支付累计退款均为零。
- 客户、商家分别提交证据。仅有客户证据时复核被拦截，客户和商家调用复核接口均返回 HTTP 403。平台复核员无法将无凭据的明细计入，也无法移除已经验收并入账的明细。
- 独立复核保留已验收两次，将 ¥99.99 和 ¥100.02 按原付款合计退回 ¥200.01。并发两次复核及到账后的第三次复核均返回同一退款号，两次确认均保持结案。台账只有一笔退款，MockPay 原付款累计退款 ¥200.01，预收余额为零。

| 凭据 | 编号 |
| --- | --- |
| 订单 | `82de521e-02b1-4a48-a7ff-5c015781e292` |
| 报价 | `cd9f0065-260d-46e8-8036-c5e002fff41f` |
| 原 MockPay 付款 | `4b540597-aa99-47d1-acf5-5c66b1c04bb4` |
| 争议 | `48c3cf08-48ec-4596-a7ac-5f618fb7a112` |
| 退款 | `5139f941-52a7-47a2-8275-c5cd2ba026a9` |

主仓归档 `artifacts/acceptance/WK-20261205-05/S24` 保留 `S24-dispute.json` 和 `S24-dispute.trx`，包括成交分摊、两次履约编号、到期前后冻结状态、双方举证、复核及退款台账。争议专项与无争议到期退款回归共两项通过，回归报告为 `S24-expiry-regression.trx`。自动化源码提交 `4fc0b953`，本轮业务逻辑无需修订。临时库与隧道已关闭。普通提前解约、正式客户端履约入口及支付渠道联验待办。未部署、未上架。
