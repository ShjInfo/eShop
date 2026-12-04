# S26 门店设备月度巡检三端走单

工作编号 WK-20261205-02。主仓 `D:\netmaui\eShop`。隔离 PostgreSQL、隔离测试店铺和 MockPay 承载本轮验收。三端由买家从商汇方卡进入详情，确认月度报价后创建实际隔离订单。付款、巡检报告、维修加项、验收及争议用对应角色调用实际业务接口。

## 示例主图

用内置图像生成制作 [设备巡检主图](../../src/WebApp/wwwroot/images/demo-monthly-equipment-inspection.png)，从模板图集选用并保存为隔离草稿的主图。SHA-256 为 `ba34516a90405d92c66d3a0f473f50d3b13827d0760d2192f95acf0daf2bed9a`。

> Square photorealistic marketplace cover for a monthly equipment inspection service at a small local retail store. A maintenance technician seen from the shoulders down wears simple work gloves and uses a digital temperature probe next to an upright glass door display refrigerator, with a clipboard and quiet convenience-store shelving in background. Focus on technician's hands and refrigerator, clean composition readable as a square thumbnail, natural light, no legible numbers, text, logos, address or identifiable people. Professional routine inspection, no damaged equipment.

## 计价、验收和资金验收口径

- 冷藏柜月度巡检基础费 ¥180，包括两次检查，每次成交分摊 ¥90。详情显示两次档期和报价规则。
- 首次巡检发现需更换密封条。独立加项报价人工 2 工时 × ¥40，配件 2 件 × ¥20，共 ¥120。客户核对后另行确认并付款。未确认、确认但未付款、或施工记录未关联完整已付款明细均被后台阻止。
- 新订单的基础费按实际验收的巡检次数入账，月末做整单结案。旧单已验收但尚未入账的巡检明细仍可在月末结算。维修加项使用独立付款及入账凭据。
- 漏检时争议处理仅冻结未履约基础费 ¥90。核对复核前原付款未发生退款、待确认争议无法自行结算，复核后按成交分摊退款，重复处理沿用原退款号。

## 订单和凭据

| 端 | 月度订单 | 独立维修加项订单 | 结果 |
| --- | --- | --- | --- |
| Web | `4cdee63d-9442-41b1-bf85-a8d4f3f2a391` | `e4b9d372-c1f0-4003-85c3-fa05502c8095` | 两次均验收，结算基础费 ¥180 和独立维修费 ¥120 |
| Windows | `493cb192-08b4-4842-b84d-4d66453b186b` | `0fbf65a6-96c8-4518-9c63-641db86da969` | 两次均验收，结算基础费 ¥180 和独立维修费 ¥120 |
| Android | `419d2dd2-b6e2-4cb2-9194-67487bcf61b5` | `b0142de0-cbdd-4f42-9566-5c0401cb220c` | 首次验收结算 ¥90，已付维修费 ¥120 月末结算，第二次漏检原路退 ¥90 |

三端均验证同次并发验收仅一次入账。Android 争议 `59209598-f233-4126-9518-b017fc838e2d`，基础费原付款 `2fb7295d-6756-4e21-ba8a-f792170f78d4`，独立维修原付款 `b65277e3-40b8-4f60-b752-48ac6efb1275`。复核前基础单未履约预付款为 ¥90，两个付款的累计退款均为 ¥0。双方举证后，独立复核员不能保留无报告的漏检明细。月底批准基础费原路退款 `08c7efe3-d7bf-440a-8057-89364634e816`，重复复核和结案保留同一退款凭据，店铺账和原付款渠道只记录一笔 ¥90。独立维修款累计退款仍为 ¥0。

源码提交 `4fcfdadf`。本机验收目录 `artifacts/acceptance/WK-20261205-02/S26`，含三端各四张截图、三笔基础订单与三笔维修订单的报价、巡检验收、付款及退款凭据和三端 TRX。Windows 使用隔离验收构建，Android 使用模拟器。正式店铺未上架，正式履约入口、跨服务月续单和故障响应计时待联验。

三端验收通过，S26 独立后台、S24 套餐和 S20 独立加项回归共 3 项通过。报告为本机任务归档中的 `monthly-maintenance-regression.trx`。隔离数据库、隧道和启动器已关闭，原预发布无需重启。
