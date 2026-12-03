# WK-20261204-03 家电维修商品三页布局

以 S04「上门维修安装」中的空调上门检修做布局示例。隔离预览入口为 `http://127.0.0.1:54180/__preview?role=customer&view=repair`，追加 `&page=seller` 或 `&page=detail` 可直达对应页面。页面需要开发环境登录，并显式开启 `ServiceAgreementPreview:ApplianceRepairEnabled`。

| 页面 | 布局 |
| --- | --- |
| 店铺上架 | 填写适用设备与故障、上门范围、检测费、人工单价和示例时长、配件规格及价格、验收约定。右栏显示分项报价和商汇方卡。 |
| 商汇列表 | 沿用 1:1 方形封面，只把示例 ¥60 标为「次上门检测」的单价，并提示人工和配件以本单报价为准。 |
| 商品详情 | 单列上门检测、人工、配件三项，明确示例合计。人工计量采用 S04 后台的分钟口径。下单前核对本单报价，现场新增配件要先确认，再核对试机、人工分钟、实际用件及退款分项。手机先显示费用。 |

初始样例检测 ¥60、人工 ¥2／分钟 × 30 分钟、排水软管示例 ¥80／件 × 1 件，合计 ¥200。Chrome 实测将检测费修改为 ¥80、人工改为 ¥2.50／分钟 × 24 分钟、配件改为 ¥120／件 × 2 件，卡片显示 ¥80 检测费，详情分项显示合计 ¥380。另验证检测费为空时拦截、零件数按零计算和 390 像素手机页面无横向溢出。截图和浏览器日志在 `E:/Temp/eshop-wk1204-repair`。

此前 S04 的交易验收样例为灯具安装。空调检修的隔离交易接口验收见 [WK-20261204-05](WK-20261204-05-appliance-repair-acceptance.md)，从方卡进入详情和下单的实测见 [WK-20261204-06](WK-20261204-06-appliance-repair-browser.md)。正式发布待办。

封面由内置 ImageGen 生成，保存至 `src/WebApp/wwwroot/images/demo-appliance-inspection.png`。

> Square 1:1 realistic editorial photograph for a Chinese online marketplace product called home air-conditioner inspection. A professional home appliance technician indoors standing beside a wall-mounted white split air conditioner in a tidy apartment, using a simple handheld diagnostic instrument without exposed wires, while a resident looks on from a little distance. Natural window daylight, warm off-white walls, muted blue workwear, plausible domestic setting, center the appliance and technician for thumbnail cropping. No readable text, no brands, no watermarks; illustrative service scene, no implied specific company.

## WK-20261204-04 检测费与现场加项复核

- 店铺上架页说明方卡使用上门检测费。上门检测、维修人工、配件继续分列，配件数量为零时明确显示「示例未计配件」。
- 商汇方卡明确「仅含上门和故障检测」「维修人工、配件另计」。示例合计出现在详情报价明细中。
- 详情先说明方卡价包含的服务，再列示检测次数、人工单价和分钟、配件规格与数量。下单前确认本单分项报价。现场新增配件另列规格、数量、单价与合计，客户确认并单独付款后才使用。可展开一件新增配件的报价示例，原报价合计保持独立。

Chrome 桌面和 390 像素手机视口复测，验证列表检测价、三项合计、零配件提示、加项报价与原报价分开、手机先看报价。截图与日志在 `E:/Temp/eshop-wk1204-repair`，文件以 `wk04-` 开头，浏览器日志为 `browser-wk04.log`。本次仍为隔离布局复核。
