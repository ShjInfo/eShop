# WK-20261203-38 S07 预约咨询页面预览

预览入口为 `http://127.0.0.1:54178/__preview?role=customer&view=consultation`。`page=detail` 可直达商品详情，`page=seller` 可直达店铺表单。同一个浏览器页面内可沿顶部导航继续当前演示。页面需要开发环境、登录会话，以及显式启用 `ServiceAgreementPreview:ConsultationEnabled`。

| 页面或环节 | 操作 |
| --- | --- |
| 商品列表 | 展示商品名称、咨询方式和时长、店铺与人员、预约费及最近档期。 |
| 商品详情与售前 | 核对服务范围、咨询人员、交付凭据和取消规则。可查看一段模拟私聊，再选择可预约时段。 |
| 店铺上架 | 打开 S07 表单。填写名称、范围、方式、时段、预约费及付款后显示的接入信息。页面显示已核准的演示人员，拒绝重叠档期。点击模拟上架后查看本次页面会话中的商品列表。 |
| 客户下单 | 选择档期，核对同一份预约信息、价格和协议。勾选核对后提交预约并模拟付款。 |
| 服务中 | 在订单中切到店铺／咨询人员角色，签到、签退并提交实际分钟。切回客户角色核对记录。 |
| 售后 | 开场前取消全额原路退。对实际分钟有异议时提交复核，冻结预付款，双方补齐凭据后复核员才可处理。退款申请和模拟应答分别留在订单凭据中。 |

预览在当前页面会话中使用合成商品、角色、证据与付款应答。刷新页面会重置演示。真实付费预约、私聊、支付和上架尚未接入该预览，后台验收见 [WK-20261203-37](WK-20261203-37-consultation-flow.md)。正式服务无需重启。

## 界面实测

Chrome 桌面及 390 像素移动视口实测。桌面走通模拟上架、列表和详情、预约付款、完整履约、开场前取消和咨询时长争议。复测档期重叠、未确认协议和单方凭据均阻断下一步。以 ¥70.79 预约费核对三条路径，完整履约结算 ¥70.79，开场前取消退 ¥70.79，20 分钟争议复核后结算 ¥47.19 并退 ¥23.60。

桌面详情将服务介绍和档期并列，手机端调整为先看服务范围和人员，再选档期，随后展示完整取消规则。浏览器已打开列表、详情和店铺上架表单。正式接入时，建议将店铺操作放入经营后台，在客户预约按钮旁同步展示取消规则摘要，并在订单首屏集中展示当前处理人、下一动作和退款进度。

截图及浏览器自动化输出位于主仓 Git 忽略目录 `tmp/wk38-consultation-ui`，文件 `01-catalog.png` 至 `08-mobile-detail.png`，以及 `browser-validation.log`。

## WK-20261203-39 商汇方卡对照

预览列表复用商汇 `MallProductCard` 和 `store-products` 网格。咨询与音响租赁并排，封面均使用 1:1 图框，咨询样例未配置主图时使用商汇通用占位图。咨询卡显示咨询方式、每 30 分钟价格和最近可约时段；「预约」进入咨询详情，时段与协议在下单前核对。正式接入时，由商家图集提供主图，由后台提供已上架服务、可预约状态和最近时段。

复测两张卡片的正方形封面等宽、咨询预约避免整页刷新且保留店铺模拟编辑结果、订单流程及移动详情。商汇原有商品和上架模板定向测试共 3 项通过。新版列表截图为 `01-catalog.png`，流程记录为 `browser-mall.log`，定向报告为 `wk39-web-mall.trx`。公共商汇目录尚未接入真实服务记录，先在隔离预览展示。

## WK-20261203-40 上架编辑模板布局调整

店铺上架页原先把 11 个字段平铺在一张卡里，唯一按钮放在卡底，右侧「上架前核对」只有三行固定信息，移动端按钮排在核对之前。本次按「可编辑项在左、核对与客户预览在右、动作在底」重排。

| 区域 | 调整 |
| --- | --- |
| 标题区 | 去掉与导航重复的「店铺上架」，改为类目说明、商品页标题、店铺与隔离演示说明；右上显示与已上架版本是否一致，编辑后变为「有未上架的改动」。 |
| 表单 | 分商品信息、预约方式与价格、预约档期三段，段间加分隔线与更大间距；字段统一两列栅格，名称、范围、接入跨列。 |
| 字段 | 必填星号，名称 60 字、范围 300 字实时计数；预约费单位放入输入框；接入方式标签随咨询方式在「客户在哪里接入」与「到店地址」间切换并配对应提示。 |
| 档期 | 标注北京时间与至少相隔 30 分钟，增加「客户将看到」的中文时段回显；时段按发布日期回读，取消后不残留未上架值。 |
| 右栏 | 客户视角卡片预览（名称、每 30 分钟价格、最近可约）、五项实时核对（完成显示已填写，未完成显示待补并可跳转字段）、人员与准入、分条成交约定。 |
| 校验 | 提交时顶部汇总待补项，字段就近报错并带 `aria-invalid`，动作条状态同时变红显示待补项。 |
| 动作 | 取消与模拟上架放入通栏吸底操作条；上架后回到列表并提示已上架，附「继续编辑」，不再无反馈跳转。 |

实测在 Chrome 1280×900 与 390×844 两档进行，脚本覆盖五项核对、状态徽标、清空名称后的计数与待补、直接上架的汇总与字段错误、到店/线上标签联动、档期重叠、修正后上架、已上架提示与继续编辑、取消，以及移动端核对清单位于动作条之前、动作条吸底、无横向溢出；客户详情与下单页仍显示同一段成交约定原文。

WebApp 单元测试 179 项中 174 项通过、5 项失败，失败均为租赁模拟向 `E:\Temp` 写入时报拒绝访问，该盘当时剩余约 14MB，与本次页面改动无关，未计为通过。截图与脚本位于 Git 忽略目录 `tmp/seller-layout`：`01-seller-desktop.png`、`02-seller-invalid.png`、`03-catalog-after-publish.png`、`04-seller-mobile-top.png`、`05-seller-mobile-bottom.png`、`10-desktop-top.png`、`12-desktop-error.png`、`13-mobile-top.png`、`14-mobile-check.png`、`verify.cjs`、`wk40-web.trx`。

隔离预览仍在本机 54178 运行，正式服务无需重启。真实上架、图集封面与交易接入不在本次范围，分别归 WK-20261203-21 与 WK-20261203-24。

## WK-20261203-41 上架表单复评

保留分段表单和吸底操作条。右栏先列上架核对与人员准入，再显示与商汇同组件的方卡。核对项直接聚焦本页对应字段。提交时聚焦首个待补项；清空价格或任一档期后，预览显示待填提示并阻止上架。

在商品信息之后加入图集。隔离会话可加图、改主图和移除图片。主图同时更新编辑预览和模拟上架后的方卡，客户详情可展开其余图片。取消编辑保留已上架版本。正式商品图集与交易接入沿用独立任务管理。

Chrome 桌面及 390 像素手机视口复测通过，覆盖定位字段、清空价格与档期、档期重叠、伪装图片拒绝、选主图及取消复原。商汇及模板相关定向 4 项通过。截图 `wk41-seller-desktop.png`、`wk41-seller-gallery.png`、`wk41-seller-mobile.png` 与报告 `browser-wk41.log`、`wk41-web.trx` 位于 `tmp/wk38-consultation-ui`。

## WK-20261203-42 商品详情图

S07 隔离样例的详情页直接显示店铺主图，图集有多张时显示缩略图并标注当前选择。进入详情默认显示主图。示例照片标有「线上咨询场景示意」。商汇方卡与详情使用同一份店铺图集，店铺可在上架表单中更换主图、增删图片。

样图由内置 ImageGen 生成，保存至 `src/WebApp/wwwroot/images/demo-consultation-online.png`。原提示与保留原构图的第二次生成指令如下。

> Generate a square photorealistic natural editorial product-detail photo for an online 30-minute one-to-one introductory consultation service shown on a Chinese marketplace. On a tidy pale oak desk, a laptop shows a warm professional Chinese consultant in an ordinary dark teal cardigan speaking in a simple video call; in the foreground, seen from beside the customer, a hand writes a few abstract unreadable marks in a notebook. Calm, approachable, daylight, neutral sage and ivory accents. Compose the laptop and notebook clearly in the central square with comfortable margins, suitable for a square marketplace cover and a larger detail image. Preserve a natural, credible non-stock-photo feeling. No readable text, no logos, no watermark, no legible personal data.

> Keep the square online consultation photo just generated. Preserve its people, laptop video call, notebook, natural daylight, clear composition and colors. Return the photograph only, no added text or branding.

Chrome 桌面与 390 像素手机视口复测通过。验证首次进入加载示例主图、添加第二张后可切换和返回主图、预约入口可用、手机无横向溢出。截图 `wk42-detail-desktop.png`、`wk42-detail-mobile.png` 及报告 `browser-wk42.log` 存于 `tmp/wk38-consultation-ui`。
