# WK-20261204-03 家电维修商品三页布局

以 S04「上门维修安装」中的空调上门检修做布局示例。隔离预览入口为 `http://127.0.0.1:54180/__preview?role=customer&view=repair`，追加 `&page=seller` 或 `&page=detail` 可直达对应页面。页面需要开发环境登录，并显式开启 `ServiceAgreementPreview:ApplianceRepairEnabled`。

| 页面 | 布局 |
| --- | --- |
| 店铺上架 | 填写适用设备与故障、上门范围、检测费、人工单价和示例时长、配件规格及价格、验收约定。右栏显示分项报价和商汇方卡。 |
| 商汇列表 | 沿用 1:1 方形封面，只把示例 ¥60 标为「次上门检测」的单价，并提示人工和配件以本单报价为准。 |
| 商品详情 | 单列上门检测、人工、配件三项，明确示例合计。人工计量采用 S04 后台的分钟口径。下单前核对本单报价，现场新增配件要先确认，再核对试机、人工分钟、实际用件及退款分项。手机先显示费用。 |

初始样例检测 ¥60、人工 ¥2／分钟 × 30 分钟、排水软管示例 ¥80／件 × 1 件，合计 ¥200。Chrome 实测将检测费修改为 ¥80、人工改为 ¥2.50／分钟 × 24 分钟、配件改为 ¥120／件 × 2 件，卡片显示 ¥80 检测费，详情分项显示合计 ¥380。另验证检测费为空时拦截、零件数按零计算和 390 像素手机页面无横向溢出。截图和浏览器日志在 `E:/Temp/eshop-wk1204-repair`。

此前 S04 的交易验收样例为灯具安装。空调检修、本预览下单和交易接入、真实上架分别待验。

封面由内置 ImageGen 生成，保存至 `src/WebApp/wwwroot/images/demo-appliance-inspection.png`。

> Square 1:1 realistic editorial photograph for a Chinese online marketplace product called home air-conditioner inspection. A professional home appliance technician indoors standing beside a wall-mounted white split air conditioner in a tidy apartment, using a simple handheld diagnostic instrument without exposed wires, while a resident looks on from a little distance. Natural window daylight, warm off-white walls, muted blue workwear, plausible domestic setting, center the appliance and technician for thumbnail cropping. No readable text, no brands, no watermarks; illustrative service scene, no implied specific company.
