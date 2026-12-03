# WK-20261204-07 房屋中介三页预览

沿用 S11「房源与场地引荐」，选择住宅租房中介做样例。方卡售卖的是引荐服务，参考房租、基础引荐费和条件成交佣金分列。费用均为演示数据。

| 页面 | 预览内容 |
| --- | --- |
| 店铺上架 | 房源片区、户型、参考月租、委托凭据索引、可编辑图集与封面、服务交付标准和期限。单独填写基础费、成交佣金及付款方。 |
| 商汇列表 | 复用商汇方卡，标示 ¥100／次基础引荐费，成交佣金按条件另计。 |
| 商品详情 | 展示示例租金 ¥3,200／月、基础费 ¥100 及条件佣金 ¥900。正式租赁合同经核验后由约定付款方另行确认支付，意向书和看房预约均不触发佣金。详情说明引荐验收、授权看房、未履约退款和争议暂停结算。 |

Chrome 桌面复测委托索引缺失时拦截、图集添加和更换封面、基础费从 ¥100 修改至 ¥120 后方卡和详情同步、方卡点击进入详情以及内部授权索引不对外显示。390 像素详情先显示中介费，页面无横向溢出。截图与浏览器脚本在 `E:/Temp/eshop-wk1204-housing`。WebApp 和隔离宿主构建通过。主仓实现提交 `78f313d`，本地预览端口 `54181`，仅开发环境启用。后续 [S11 隔离交易验收](WK-20261204-08-housing-referral-transaction.md) 单独记录。未上架，正式服务无需重启。

封面由内置图像生成工具生成，保存为 `src/WebApp/wwwroot/images/demo-housing-referral.png`。提示词为「Square 1:1 photorealistic editorial photograph for a residential rental brokerage service preview. Bright modest two-bedroom apartment living room in a contemporary Chinese city, neutral white walls, light wood floor, sofa, a rental agent in understated navy smart casual clothes showing the living room to a prospective adult tenant in a beige jacket, both candid in three-quarter rear view. Balanced natural window light, warm inviting realist photography, credible everyday rental unit, center apartment and people for crop. No readable text, no logos, no watermark or identifiable address. Illustrative scene, not an advertisement for an actual property.」
