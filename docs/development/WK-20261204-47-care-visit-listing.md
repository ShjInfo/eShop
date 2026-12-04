# S21 上门照护三端走单

工作编号 WK-20261204-47。主仓 `D:\netmaui\eShop`。隔离样例为上门喂猫，使用独立临时 PostgreSQL、隔离商品入口和 MockPay。

## 示例主图

使用内置图像生成制作上门喂猫示例，保存为 [demo-home-cat-care.png](../../src/WebApp/wwwroot/images/demo-home-cat-care.png)。店铺在样例草稿中从图集选用、设为主图并保存。

> Square photorealistic product listing cover for a routine at-home cat care visit: in a clean warm apartment, a casually dressed caregiver seen from the shoulders down sets a stainless water bowl beside a relaxed tabby cat, with a second bowl and simple neutral interior. Main subjects centered and readable at small square thumbnail, natural light, realistic documentary style. No text, logos, faces, house numbers, actual keys or personal information.

主图 SHA-256 为 `c8ac27e186732b5e6f5586e4f702ba8e1e865f237a4a454d9b14492519415ce9`。

## 隔离验收范围

- 三端的店铺编辑、方卡、详情和下单页面保存截图。买家确认 ¥90 报价后下单，每次 30 分钟、成交分摊 ¥45。到访时间和验收规则在详情可见，地址和钥匙编号由订单专用接口提供。Windows 和 Android 使用隔离验收包，Android 使用模拟器。
- 照护员在本次预约窗口内读取本单地址、模拟钥匙交接编号和照护范围。客户确认本次交接后才可登记照护，满时才可提交凭据，由原客户逐次验收。测试中使用模拟地址及交接编号，履约和售后用不同角色调用实际后台接口。
- 漏访时比对订单预付余额及成交分摊，核对结算阻断、双方举证、复核权限、原付款退款和付款记录中的累计退款。检查重复提交沿用原退款号及后台入账金额。

## 三端订单和处理凭据

| 端 | 主订单 | 原付款 | 实测结果 |
| --- | --- | --- | --- |
| Web | `7aeacda3-2686-402d-9aa4-b7af2f991897` | `9f1df978-b9f5-4f72-8ba1-2e9e5e3eb99c` | 两次都验收，结算 ¥90 |
| Windows | `81f2fa05-3dcc-40e8-ba9f-6a8665d8f61f` | `63bb0deb-d40a-42c0-a21f-0db1eb4c8504` | 两次都验收，结算 ¥90 |
| Android | `d0beb878-2750-4a7d-a887-a7a48e18b549` | `424d210e-8876-46b4-ab42-88f9f8a23761` | 首次验收结算 ¥45，第二次漏访，冻结并原路退 ¥45 |

原客户、店主、照护员、复核员和无关会员使用不同身份。未付款时原客户无法查看敏感资料，照护员只在其负责的到访窗口内可看，响应禁止缓存。未获客户交接确认的作业、提前提交履约凭据、店主代验收及漏访后补签到均被阻止。核对了每次的交接记录、作业、异常备注和买家验收凭据。

Android 单争议号 `62387a37-5b98-42b0-b23d-83ed5b16de0e`，退款号 `2cf0aca9-7199-44c4-ac3f-f91ce973f62f`。草稿在创建三笔订单后已将单次价格改为 ¥50，原订单仍按成交分摊 ¥45 办理。争议期间剩余预付款 ¥45，客户结算和商家复核被拒。到复核期限后，独立复核员只能保留有履约证据的首次到访，第二次 ¥45 返回原 MockPay 付款。重复复核和结案成功复用原凭据，后台只生成一条退款，支付渠道累计退款 ¥45。

源码提交 `de7d00e6`。本机归档在 `artifacts/acceptance/WK-20261204-47/S21`，含三端各四张截图、每笔订单和处理 JSON、汇总及三端 TRX。首次运行加载了旧 API，未见新图库。重建 API 后三端成功下单，验收用例把未授权复核员被拒的返回码预期从 404 校正为 403，最终三端重跑通过。S21 独立后台用例复测通过，S20 代递和 S24 园艺回归通过。隔离数据库、隧道及启动器已关闭，原预发布无需重启。正式店铺未上架，实际家庭、实体钥匙和异常通知投递留待正式联验。
