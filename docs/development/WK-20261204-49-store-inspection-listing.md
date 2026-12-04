# S23 门店巡检三端走单

工作编号 WK-20261204-49。主仓 `D:\netmaui\eShop`。使用隔离 PostgreSQL、隔离店铺和 MockPay。Web、Windows、Android 验收界面从方卡进入详情、确认报价并创建实际隔离订单。后续付款、照片上传、验收和复核用不同业务身份调用对应接口。

## 示例主图与照片

使用内置图像生成制作 [入口灯箱主图](../../src/WebApp/wwwroot/images/demo-store-inspection.png) 和 [收银展示架模拟照片](../../tests/Shop.FunctionalTests/Fixtures/inspection-checkout.png)。分别作为 A01、A02 模拟点位照片，A01 也作为店铺草稿主图。

> Square photorealistic marketplace cover for a storefront inspection service. Show a small neutral modern local convenience shop entrance with a lit rectangular blank lightbox above it, an anonymous inspector seen from behind holding a phone to capture the lightbox in the foreground, indoor shelves through the glass in soft focus. Neutral warm daylight and centered readable composition. No readable text, logo, address, or identifiable people. This is an intentionally synthetic shop used for visual testing.

> Square documentary photo for a synthetic retail inspection fixture, showing a small freestanding gray merchandise rack with neatly arranged unmarked paper cartons immediately beside a modest store checkout counter and cash terminal, photographed clearly from front at standing height, softly lit compact local shop, no people, no faces, no visible words or numbers, no logos. The rack is the main subject, entirely visible. Natural photography.

A01 图像 SHA-256 为 `51b132d1e0438cd3e09766d52a37608857dc61f16c722521e39e742c792579cf`，A02 为 `b08ad50a0fcd83461874fdaa6bab7a0ea9155cb44851ee684c1748c0ef584cd9`。

第 89 号迁移增加点位照片记录和报价的照片要求。已有报价保留历史约定。新 S23 报价要求按订单明细绑定 JPEG／PNG 照片并逐点验收。照片加密存储，授权读取禁止缓存。已提交报告的照片不能替换。

## 三端订单与结果

| 端 | 订单 | 原 MockPay 付款 | 实测结果 |
| --- | --- | --- | --- |
| Web | `2e8e66ac-4e91-4dda-bcec-4b20a7d6d218` | `82caf5bc-cd3b-4a48-9dc2-e3e51cd8c8c0` | 两个点位分别上传照片、提交报告及验收，结算 ¥120 |
| Windows | `e628324d-5a25-4ff8-a0ea-ae812d05b2c4` | `9e8d9b30-5ff0-47d0-b84b-c92d6f40a576` | 两个点位分别上传照片、提交报告及验收，结算 ¥120 |
| Android | `7a61556f-4e49-4768-bf17-9b144954333e` | `38daa30f-cd16-4ddd-a92d-21be7a9e2aff` | 实付 ¥120，仅 A01 验收、结算 ¥60。A02 漏检，冻结并原路退款 ¥60 |

后台拒绝不匹配的点位数量、重复点位、擅改价和未确认报价的下单请求。照片上传须在付款、点位交接确认及巡检记录之后。无照片、错点照片、文件类型与内容不符和无权账号均被拒。验收须由客户按对应点位和报告完成。重复上传相同编号和原内容沿用原凭据，重复验收未增加已结算金额。

Android 单争议号 `6e50d1b7-0831-43ef-8743-4398b97cc7d2`，退款号 `c7fbc299-e52c-4a1a-a21e-607a82032758`。争议期间，未履约点位的预付款保留 ¥60，禁止自行结算和补写照片；网关累计退款仍为 ¥0。经双方举证，独立复核员读取 A01 的原图并确认，A02 无报告不可保留。后台按下单分摊向原付款退 ¥60。重复复核与结案复用原凭据，店铺账本及支付渠道只记录一次退款。

源码提交 `a18f0d6f`。本机验收目录 `artifacts/acceptance/WK-20261204-49/S23`，含三端各四张界面截图、五张通过原字节摘要核对的模拟照片、逐笔订单和处理 JSON、三端 TRX。Windows 使用隔离验收构建，Android 使用模拟器。正式店铺未上架，真实门店现场拍摄及正式端的上传界面联验待办。

三端用例通过，S23 后台、S20 文件流转及第 89 号迁移回归共 8 项通过，含四个宿主的迁移资源一致性、空库初始化和存量数据保留。结果保存在本机同任务的 `store-inspection-regression.trx`。本轮隔离数据库、隧道及启动器已关闭，原预发布无需重启。
