# S22 录音转写三端走单

工作编号 WK-20261204-48。主仓 `D:\netmaui\eShop`。本轮使用隔离 PostgreSQL、测试店铺、MockPay 和匿名合成 WAV。前台负责报价确认及下单，后续付款、文件限权、交付、验收和争议由自动化按实际角色调用业务接口。

## 示例主图

用内置图像生成制作 [录音转写主图](../../src/WebApp/wwwroot/images/demo-recording-transcript.png)，从模板图集中加入隔离草稿并手动设为主图。SHA-256 为 `cea14f6b8eae847e97d4599d56e6651b4ddddbe50b3b50bdce3864d423f28615`。

> Square realistic marketplace cover for audio transcription service, an unbranded small dark digital voice recorder and over-ear studio headphones centered on a warm desk with a laptop partially out of focus in the back showing a simple abstract sound waveform without letters or digits, softly lit modern studio, natural editorial product photography. Uncluttered composition legible in small square thumbnail. No people, logos, readable text, names or personal information.

## 测试口径

- 按 3 分钟音频锁定 ¥12.50／分钟，成交两批分别为 1 分钟 ¥12.50 和 2 分钟 ¥25，共 ¥37.50。验证超出已确认长度、擅自改价、未确认报价下单及未支付交付均不可执行。
- 原录音加密存储，客户和受托人通过本单权限读取，撤销受托权限立即生效。订单详情不下发原录音标识。无关会员、未被指派的店主和复核员不能读取原件；复核员依据交付摘要、客户验收记录及双方举证处理。
- 逐段交付及验收，提出返工后旧版不能验收，最新一版只入账一次。争议期间停止补交、验收和日常结算；复核按原成交分摊处理漏转部分。模拟退款待确认时不能结案，重复处理沿用同一退款凭据。

## 三端订单和处理凭据

| 端 | 订单 | 原 MockPay 付款 | 实测结果 |
| --- | --- | --- | --- |
| Web | `6609369f-2fa1-4dcf-8a60-3366cf3d5247` | `e7d3c2fd-90cc-4aaa-9bf7-374919c5517e` | 两批验收，结算 ¥37.50 |
| Windows | `8e825450-bbc1-464d-ae4d-3ba9abb3aded` | `740bd551-0992-48ac-8c42-5e0794d9a307` | 两批验收，结算 ¥37.50 |
| Android | `3b258aeb-48c7-41fa-a84c-571f26d5e9c2` | `e7db7000-5807-4818-a9f6-6236fbf5caaa` | 首批验收后结算 ¥12.50，漏转的两分钟冻结 ¥25，原路退 ¥25 |

Android 争议 `058846fe-5f87-4816-b939-c9b1fa63e5ae`，退款 `23560c53-528b-48e3-8339-dd3ca1bc9b1d`。首批以返工后的第二版验收入账，重复验收未增加收入。第二批缺少书面成果，后台禁止用口头说明当作交付，禁止争议期间补转后直接结算。复核重试沿用同一退款号，核对店铺账和原付款渠道只退一次 ¥25。

源码提交 `723c82f9`。本机凭据目录 `artifacts/acceptance/WK-20261204-48/S22`，含三端各四张截图、三笔下单和逐笔处理 JSON 及三端 TRX。原始音频、转写内容正文和凭据访问密钥未随验收包归档。Windows 和 Android 使用隔离验收构建，Android 运行在模拟器。未上架；真实录音、其他音频格式、非整分钟及原文件保留期结束后的处理待正式联验。

三端验收用例及独立后台回归全部通过。后台回归覆盖 S22、S08 合同审阅、S09 翻译、S10 档案整理，结果保存在同任务归档的 `document-regression.trx`。本轮隔离数据库和隧道已关闭，原预发布无需重启。
