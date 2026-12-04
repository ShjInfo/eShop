# G08 番茄炒蛋与 S19 油烟机深洗三端隔离验收

工作编号 WK-20261204-36。使用主仓 `D:\netmaui\eShop`、Hyper-V 预发布来宾内的临时数据库、本机测试托管进程和 MockPay。订单由买家从隔离商汇方卡进入详情后提交。店铺编辑截图使用商家账号，下单使用客户账号。付款后的商家、客户和平台复核操作由自动化夹具分别以当事人身份调用实际业务接口。Android 使用隔离模拟器。

## 路径和验收范围

- G08 按每盘 ¥18 和预约柜台自取时段成交。当日示例为一盘 300 克。支付后商家提出同价换成青椒炒蛋，保留份量、食材和过敏原。后台拒绝未付款时改菜、其他账号确认、买家确认前出餐、出餐前自取及错误自取凭据。订单客户确认换菜后，商家登记出餐，客户核对本单凭据自取，结算 ¥18。
- S19 从模板图集选择油烟机深洗图为主图。基础报价为两台各 ¥160，共 ¥320。额外油盒除垢独立报价 ¥40。客户先确认基础报价再下单，加项需另行确认并付款。每台各自保留交接、施工及验收。第一台做完并验收，第二台漏洗，争议先冻结 ¥160，平台复核后由原基础费付款退回 ¥160，重复复核沿用同一退款号。
- 图像一致性以编辑页所用主图的 SHA-256 对照客户方卡和详情图片响应。隔离入口只读已授权的指定店铺草稿，订单入隔离库。正式商品列表、支付渠道和发版另行办理，本次未上架。

## S19 示例图

图片由 Codex 内置 ImageGen 生成。从模板图集选用并明确设为主图后保存。[油烟机深洗示例图](../../src/WebApp/wwwroot/images/demo-range-hood-cleaning.png)

> Square 1:1 photographic marketplace cover for professional deep cleaning of a Chinese home kitchen range hood. Close-up of matte stainless steel under-cabinet range hood, in a clean modest Chinese apartment kitchen, a gloved cleaner’s hand removing the metallic grease mesh filter over an uncluttered countertop. Soft natural daylight, recognizable equipment centrally framed within a square, realistic tools and proportions, tasteful neutral colors with a small teal microfiber cloth. No writing, logos, borders, price, or collage.

## 样单与处理凭据

下表每端均核对店铺编辑、方卡、详情、下单四张实拍截图。主验收共 24 张，含复测共 40 张。G08 三端共用主图摘要 `03967fe0c274654b69e0cd3a11f8ae38d5eac580e0734ea1552a251d1a50cfd9`，S19 共用 `6e6f81a8b2e04f4d5497c96e265294ad5fb885140e8282f7650739b4d2419aa6`。

| 类目 | 端 | 主订单 | 自取凭据或退款号 |
| --- | --- | --- | --- |
| G08 | Web | `450f9fad-e42a-4d25-a8ae-48aaf3cd2908` | `c5a4892e-03af-4276-a762-980a742894a5` |
| G08 | Windows | `9a3e76dc-c46d-411d-90f2-d45a08faf2c7` | `641fe144-a6c3-4c2e-95a1-e3e42e2a4606` |
| G08 | Android | `39d2cc8c-9205-4f76-bdc3-bd595de5e2bc` | `4627b6d5-11e2-4ca0-bf63-d49cbcc48687` |
| S19 | Web | `8a011128-2b77-422c-b304-aca2ceaf3dbc` | `eb208b58-86d0-4275-bfa2-3230acee3d9e` |
| S19 | Windows | `bccc41ed-3f85-47b7-9973-32b7e74d58b9` | `eba49ae9-a963-482d-9a7f-272c54ebd9ea` |
| S19 | Android | `cc993bc4-9839-4d33-988f-335e4aad96bb` | `4abcae75-6209-4499-9934-86bf4cd4740c` |

证据保存在主仓 `artifacts/acceptance/WK-20261204-36`。每端的 `order.json` 为前台创建回执，`processing.json` 保留付款、换菜确认、自取，或加项订单、交接、验收、争议与退款。S19 的 `settlement` 是发起复核的初始响应，到账由 MockPay 原付款累计退款金额核验，并在到账后将争议标为 `closed`。共核对九笔主样单及加项单，Web 复测单和 S19 首轮样单留在独立目录。四份主验收 TRX 均通过。

Windows 由本机独立进程启动自包含验收包，绕开测试宿主直接创建 WinUI 进程时的启动退出。Android 使用独立验收包和模拟器。临时数据库与隧道已关闭，原预发布服务无需重启。实施提交 `a570b737`。G08 专用入口的部分缺盘退款，以及两类正式商汇入口和正式支付联验仍待办理。
