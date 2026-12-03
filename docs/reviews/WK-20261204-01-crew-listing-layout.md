# WK-20261204-01 S05 临时装卸三页布局

在 `D:\netmaui\eShop` 主仓增加开发环境预览，开关为 `ServiceAgreementPreview:CrewEnabled`。本机测试入口为 `http://127.0.0.1:54179/__preview?role=customer&view=crew`，可追加 `&page=seller` 或 `&page=detail`。页面内切换可保留本次模拟编辑内容。

| 页面 | 内容 |
| --- | --- |
| 店铺上架 | 商品信息、作业安排、工时与计价三组。右侧先核对两人各自时长、合计人工时和参考预付款，再看商汇方卡。页面展示样例主图。 |
| 商汇列表 | 复用商汇商品卡片和 1:1 封面，展示 S05 名称、两人服务、每人工时参考价和「先核对报价」。点「查看详情」进入详情页。 |
| 商品详情 | 左侧显示主图、范围、地点和拟开工时间。右侧区分单价、预付上限、参考预付款，并列出逐人确认、超额先确认、缺员与异议处理。 |

初始样例每人 240 分钟，合计 8 人工时，单价 ¥50，参考预付款 ¥400。按人计算并取到分后汇总。套用 S05 已有的 30–480 分钟和单价 [¥1, ¥10000] 边界作为演示校验。正式成交、逐人占档、支付、工时验收、争议和退款沿用独立任务跟踪。

Chrome 桌面与 390 像素手机视口实测三页。编辑后将参考单价改为 ¥60、两人各 180 分钟，列表和详情同步，预付款显示 ¥360。也验证了时长越界被拦截、商汇封面为正方形、手机没有横向溢出。商汇和模板定向 3 项通过。截图及浏览器验证文件在 `E:/Temp/eshop-wk1204-crew`。

示例图使用内置 ImageGen，保存至 `src/WebApp/wwwroot/images/demo-temporary-loading.png`。

> Create a square realistic editorial photo for a Chinese marketplace listing of a two-person temporary warehouse loading and unloading service. Two adult warehouse workers in simple navy work clothes and protective gloves coordinate transferring closed, unbranded cardboard cartons between a waist-high trolley and the loading area of a small clean warehouse. Medium-wide view, cartons fully supported, natural approachable daylight, neutral warm gray industrial colors with a quiet green accent. Keep the main scene centered for a 1:1 product tile and visible full-size in the product detail. No readable text, branding, watermark or legible personal information.

## WK-20261204-02 三页信息层级复核

- 店铺上架与商品详情共用报价摘要。将计划人数、拟开工时间、每人工时单价、每人时长及参考预付款放在一起。参考预付款下面显示每人预付和人数，人选、档期及应付金额以本单确认报价为准。
- 商汇方卡依次展示每人工时单价、服务人数与先核对报价提示，底部用两行显示拟开工时间和参考预付款。手机详情先显示报价摘要，再显示图片和作业内容。
- Chrome 复测桌面及 390 像素手机视口。将开工改为 12 月 9 日 10:30、每人工时 ¥60、每人 180 分钟，确认列表与详情同步显示参考预付 ¥360，详情可见每人 ¥180 × 2 人。商汇和模板定向 3 项通过。新版截图、`browser-wk02.log` 与 `wk1204-02-web.trx` 在 `E:/Temp/eshop-wk1204-crew`。先不上架。
