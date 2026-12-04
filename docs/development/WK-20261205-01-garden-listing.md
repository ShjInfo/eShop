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
