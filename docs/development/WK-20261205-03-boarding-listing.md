# S27 宠物寄养三端走单

工作编号 WK-20261205-03。主仓 `D:\netmaui\eShop`。使用独立隔离数据库、隔离店铺和 MockPay。Web、Windows、Android 从商汇方卡进入报价详情并创建实际隔离订单。付款、授权、每日照护、归还及退款由各角色通过实际接口走单。

## 示例主图

用内置图像生成制作 [小型犬寄养主图](../../src/WebApp/wwwroot/images/demo-pet-boarding.png)，从模板图集选用并保存为隔离草稿的主图。SHA-256 为 `43dfed996a5c9360859bb09eed254b908e3fe10ec6f4448b14f986dbf18be4f8`。

> Square realistic marketplace cover for small dog boarding in a professional home-style pet boarding room. A relaxed golden-brown small mixed-breed dog on a washable dog bed, a staff member in plain clothing seen from shoulders down placing a clean bowl nearby, warm daylight, tidy and spacious boarding suite, clean folded blanket and a discrete safety gate in soft focus. Clear single dog silhouette readable at small size. No collars with legible tags, text, signs, logos, identifiable people or private addresses.

## 授权及处理口径

- 预订四个完整寄养日，每天 ¥80.01，合计 ¥320.04。接管前由买家确认承办范围及宠物标记，双方核对原有状态和随身物品。每个已完成的整日记录喂食、照护和状态，归还后拒绝新增未履约日。
- 第 90 号迁移记录客户的限时代接授权、撤销、关联的归还凭据和实际签收人。商家发出归还时指定本单有效授权，代接人仅能核对并签收本次归还。撤销授权会同时撤回尚未签收的对应归还凭据。
- 归还经签收且无开放争议时，已验收并完成的天数入账。未履约部分在争议期间保留，复核按成交分摊退回原付款。如果归还前就存在争议，原款保留至独立复核。

## 三端订单及交接凭据

| 端 | 订单 | 原 MockPay 付款 | 归还凭据 | 退款号 |
| --- | --- | --- | --- | --- |
| Web | `2593c010-edb9-4a38-afeb-38672ba27268` | `90419c09-8ad2-45d2-95d6-3da85609fc05` | `2edcc0c3-42c1-4081-b114-978b6fd9ef68` | `89e2bda1-b3a2-4458-8a74-bbd66e6a4950` |
| Windows | `cd21e279-f2e8-4e32-96df-14ae4c578520` | `edf67598-895e-4871-9f87-ca27f639a75a` | `0e143f41-b932-447e-9415-9c64bf84f044` | `7630f649-26ab-45f0-8254-195337ea20d0` |
| Android | `b9a571ed-8598-49d9-a8b0-c66d3a3b2cd6` | `8b6a8b71-1a30-49cd-af9a-d7b4f96a9c5c` | `cac98bd0-81af-4a8e-9327-8613e0c23cd8` | `4146f460-c854-4043-b334-03737e84069f` |

三笔均实付 ¥320.04。客户确认接管时核对同一宠物标记、原有右耳小缺口、航空箱和犬粮。记录两日的喂食、清洁、活动和状态。未完整度过的第三日、重复照护记录和错误宠物标记均被拒绝。归还按原状和物品逐项核对，归还凭据须独立于接管凭据。

Web 由客户本人提前接回，Windows 由授权代接人签收，两笔正常退回 ¥160.02。Windows 和 Android 均验证撤销授权后旧归还凭据失效，重授后只能由新的指定授权凭据对应的账号签收。代接人可读取本次归还确认，原接管详情和结算入口对代接人不可用。

Android 由授权代接人签收后进入争议 `d288c33d-9798-4ee6-8bc2-9082528332a4`，已验收两日结算 ¥160.02，未用两日冻结 ¥160.02。复核前渠道累计退款为 ¥0。双方举证后，独立复核员按成交日分摊 ¥80.01 + ¥80.01 从原支付退回 ¥160.02。复核不能保留无照护报告的日期，也不能改写已入账的两日。重复处理沿用原退款号，台账只记录一笔退款。

源码提交 `2d266c40`。本机验收目录 `artifacts/acceptance/WK-20261205-03/S27`，含三端各四张截图、各笔订单和处理 JSON、三端 TRX。Windows 使用隔离验收包，Android 使用模拟器。归还和每日照护用模拟记录及凭据编号。正式现场实拍上传和正式端的履约界面待联验，未上架。

第 90 号迁移的空库、存量数据保留、四宿主资源一致性与 S26 回归共 7 项通过，原始报告为 `migration-and-s26-regression-first-run.trx`。首轮 S27 用例错误预期复核员访问代接凭据返回 404，实际为 403，权限拦截按预期生效。校正断言后三端重跑通过。后台并行复测等待临时库锁超时，随后单独复测通过，包括归还前已有争议时保留原款及复核退款，报告为 `boarding-backend-retest.trx`。临时库、隧道和启动器已关闭，原预发布无需重启。
