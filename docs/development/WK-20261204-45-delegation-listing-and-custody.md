# S20 代递材料三端走单与文件限权

工作编号 WK-20261204-45。主仓 `D:\netmaui\eShop`。使用隔离商汇入口、临时数据库和 MockPay。三端由买家从方卡进入详情、确认报价并创建订单。后续付款、授权、上传、递交、验收及平台复核由自动化按各自身份调用实际业务接口。材料包和回执均为模拟文本文件，文件内容加密保存。正式店铺未上架。

## 示例主图

使用内置图像生成制作窗口接递示例，保存为 [demo-delegation-delivery.png](../../src/WebApp/wwwroot/images/demo-delegation-delivery.png)。隔离草稿从模板图集选用并保存为主图。

> Square 1:1 photorealistic-natural marketplace cover for a document delivery service in China. Close-up at a clean neutral public-service reception counter, one hand passing a plain tan kraft document envelope and a small unmarked receipt slip to a second hand. Soft daylight, warm wood counter and muted blue-gray background, uncluttered square crop, recognizable envelope centered. No faces, readable text, logos, official insignia, IDs, numbers, or personal data. Realistic proportions and understated local service photography.

## 三端走单与履约

Web、Windows、Android 各从商汇方卡进入详情，确认 ¥100 报价并创建一笔实际隔离订单。店铺编辑、方卡及详情主图摘要一致，SHA-256 为 `870ecda646fe60020d463a9cbabceb17c185ce6bfb4a9ca899feef58590ca58c`。Windows 使用隔离验收包，Android 使用测试模拟器。

- 委托约定仅代递，限制递交地点、授权截止及材料范围，禁止代签、改件和代付款。授权截止早于履约截止时后台拒绝报价。原客户付款后上传模拟材料包并明确授权，交接确认前、委托期限外或结算后承办人无法下载。由店主账号充当本单指定承办人；错账号、跨订单文件号和复核员读取原材料均被拒。核对了模拟材料的下载内容及加密存储。
- Web 和 Windows 各完成一单。额外等候 5 分钟，按 ¥2／分钟另报 ¥10。提前加收、超时分钟或金额不符、未经买家确认下单、确认后仍未付款即登记作业，均被拦截。承办人上传本单回执，客户可下载并验收。缺回执或提供虚假文件号时，后台拦截履约凭据登记和结算。两单各结算基础费 ¥100 和独立加项 ¥10。
- Android 单未在期限内递交，也无回执。争议冻结基础费 ¥100，禁止补记递交或结算。双方举证后平台按原付款退清 ¥100。重复复核沿用同一退款号，只有一笔退款，到账后结案。

| 端 | 主订单 | 回执文件或退款号 | 超时加项订单 |
| --- | --- | --- | --- |
| Web | `b3f78ad3-3b3a-4159-8e8a-b534cd56c7d7` | `1e7ea03d-e81f-42a2-81aa-f682b5f4b039` | `4dd2dcec-8f5d-4344-b9b2-5bf3f929dc98` |
| Windows | `763a424c-208e-4b81-abcc-223be7bde324` | `4bc01acb-91d3-4b2f-9c09-dde207971ace` | `84688edc-9e67-4ef8-808e-6cabd72a4832` |
| Android | `41853524-e518-43a3-befc-988ec8c15752` | `79384fed-a35d-4aa1-a711-156f8231c52e` | — |

Android 单原付款 `b0ace5dc-f3be-4f83-9158-b4dd51bc480e`，争议 `8c734fbe-5c69-477d-9121-19d43fda5aca`。每端各保存店铺编辑、方卡、详情和下单截图，附报价、交接、付款、模拟文件摘要和结算或退款凭据。

实施提交 `56f9b66e`，新增第 88 号迁移。最终三端及原有后台流程均通过。主验收保留 12 张截图、3 笔主单、2 笔超时加项及 5 份按原 SHA-256 校验的模拟材料或回执，位于 `artifacts/acceptance/WK-20261204-45`。首轮三笔业务凭据保留在同目录的 `first-run-cleanup-failed`。首轮报告因临时密钥目录清理失败而标记失败，改用隔离测试密钥复测通过；自动审批阻止了删除首轮残留目录 `G:\Temp\eshop_p006_1cd995120e4c`。隔离数据库、隧道及启动器已停止，原预发布无需重启，真实材料和正式环境联验待办。
