# WK-20261204-06 空调上门检修网页交易验收

在 `D:\netmaui\eShop` 主仓将隔离商汇方卡、详情和 S04 真实订单接口连通。商家在隔离后台提交两份报价，Chrome 从方卡进入详情，再读取当前客户本单报价。订单、收款、履约、争议和退款由原 S04 业务处理，收银台使用回环 MockPay，试机和双方证据为模拟文字。使用互相隔离的 Chrome 会话分别登录客户、商家和平台复核员，另用无关账号核对报价权限。

## 正常验收

| 环节 | 实测 |
| --- | --- |
| 商汇与报价 | 方卡仍标上门检测 ¥60。详情点击「查看本单报价」，本单列示检测 ¥60、按分钟人工 ¥60、原单配件 ¥80，应付 ¥200。无关客户无法读取该报价。 |
| 收款和开工 | 客户确认报价下单，打开模拟收银台付款，系统显示到账后商家确认到场开工。 |
| 加项和试机 | 商家另报价一件软管 ¥80。客户先确认，再单独付款。商家记录通电和排水试机、人工 30 分钟、原单和加项各一件。 |
| 验收结算 | 客户验收后主单及加项分别结算 ¥200 和 ¥80，预收均归零，无退款。 |

## 加项、冻结及原路退款

| 关口 | 实测 |
| --- | --- |
| 加项未确认 | 商家申报新增配件用量时后台拒绝，网页显示超出已付款确认明细，未生成报告。 |
| 加项已确认、未付款 | 清楚显示待付款。后台仍拒绝登记加项用量。客户随后支付 ¥160，刷新商家先前被驳回的页面，订单仍待试机报告，旧申报不会自动重发。 |
| 争议冻结 | 客户提出工时和用件异议后，页面显示原单 ¥200 和加项 ¥160 保持预收，冻结合计 ¥360。客户从已打开的旧验收页面提交也被后台拒绝。商家不能进入复核，复核员在争议建立前不能查看该单的复核页。 |
| 复核与退款 | 双方都未提交凭据、仅有客户凭据时，后台均拒绝复核。双方提交记录后，复核员核定人工 20 分钟、原单及加项各一件，保留检测费。原单按 10 分钟未发生人工原路退 ¥20，加项按未使用的一件软管原路退 ¥80。两个退款号分别对应原支付、订单及资金流水。两笔到账后复核员关闭争议，客户页显示两笔实退。 |

浏览器初次跑单发现，在被后台拒绝的表单页刷新，浏览器可能重新提交旧填报。现在拒绝后跳回只读订单页并显示后台结果，保留此前的服务和付款校验。复测验证加项支付后刷新先前驳回页也不会生成试机报告。

## 订单与处理凭据

| 款项 | 订单号 | 原支付编号 | 原路退款及流水 |
| --- | --- | --- | --- |
| 正常主单 | `ed9496eb-0916-488a-b318-1dd5e8cb18d8` | `1b976dea-7346-4424-b7c4-b4b54c7fcf1e` | 无退款 |
| 正常加项 | `28f39339-7fe3-477a-9954-67d918686330` | `6fb1ee8d-c2d6-47f2-8259-8d445a790d2a` | 无退款 |
| 争议主单 | `505162b5-64bc-482a-87ad-498e793d0b7d` | `99650b06-dbcb-4801-8a01-f0b2ef6133cb` | ¥20，`2a5887d9-7138-4a2a-b8f0-5c10b737332a`，流水 `1` |
| 争议加项 | `c5fabe29-a1fa-48e5-a1f5-183b53c1b474` | `cf3e3d94-bbe0-41c6-9b0d-874afd0ac045` | ¥80，`7a929884-f7b6-4f5d-a528-8653cb7a990f`，流水 `2` |

- 正常报价 `60a85d09-7541-409d-90b0-5089dfaab552`，试机报告 `2786b173-e067-4471-8d71-c8f9b21a50ee`。
- 争议报价 `b529a4da-cba9-435e-bc8e-a48ddc6a3a4b`，试机报告 `8738a258-0097-4480-8e5f-26fb12a3029f`，争议及复核 `60c48bda-24aa-4ad6-9c5a-a400958c2652`。
- 证据目录 `E:/Temp/eshop-wk1204-ac-web/attempt-final`。其中 `browser-orders.json` 对应浏览器生成的订单和试机凭据，`payment-receipts.json` 保存实际支付回调到账后的资金核对结果。截图 `04-unconfirmed.png`、`05-unpaid.png`、`07-frozen.png`、`09-review-closed.png` 和 `10-customer-refunds.png` 对应后台拦截、冻结、复核关闭及客户退款。
- 实现提交 `ac9ec21`。浏览器及 S04 接口共 3 项通过，报告 `E:/Temp/eshop-wk1204-ac-web/wk1204-06-web-final.trx`。商汇、结账及上架模板网页回归 25 项通过，报告 `E:/Temp/eshop-wk1204-ac-web/wk1204-06-web-regression.trx`。订单、截图和资金凭据导出后清理测试数据库，停止本轮隔离实例。

## 隔离运行和复现

- WebApp 仅在 `Development`、启用 `ServiceAgreementPreview:ApplianceRepairEnabled` 和 `ServiceAgreementPreview:ApplianceRepairOrdersEnabled`、指定 `ServiceAgreementPreview:ApplianceRepairShopId` 时开放此交易页。样例方卡保留本单报价编号，接口再次核对报价归属。
- 构建 WebApp 隔离宿主 `tests/Shop.RepairBrowserHost/Shop.RepairBrowserHost.csproj`，同时构建 `PlatformAdmin.API`、`ShopHost.Runtime`、`MockPay` 和 `Shop.FunctionalTests`。后三个服务构建至功能测试所用的同一个产物根目录。使用独立 PostgreSQL，执行 `ApplianceRepairBrowserConnectsCatalogToSettlement`。
- 测试环境变量为 `ESHOP_TEST_SHOP_CONNECTION`、`ESHOP_TEST_MOCKPAY_DLL`、`ESHOP_TEST_REPAIR_WEB_DLL`、`ESHOP_TEST_REPAIR_REPO`、`ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS`。若 Chrome 或 Playwright 不在默认路径，配置 `ESHOP_TEST_REPAIR_CHROME`、`ESHOP_TEST_REPAIR_PLAYWRIGHT`。宿主绑定回环地址，按每次测试生成的凭证登录。浏览器脚本为 `tests/WebApp.UnitTests/appliance-repair-live.cjs`。
- 本轮验证范围是隔离商品页和三端交易，未发布到公开目录。正式支付及发布仍待办。
