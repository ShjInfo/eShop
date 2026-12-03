# WK-20261204-10 成人技能教培三页预览

在主仓 `D:\netmaui\eShop` 沿用 S13「体验与课程场次」设计成人手机摄影实操小班示例，按单场和单席展示。本次只做预览，报名、收款、成班判定、核销和退款尚未接入该页面。

| 页面 | 展示 |
| --- | --- |
| 店铺上架 | 编辑课程内容、准备事项、开始与报名截止时间、课时、班额、每席费用、验收及自助退费时间，支持添加图集并设置封面。 |
| 商汇列表 | 统一方卡显示 ¥128／席、单场 120 分钟、开课时间、4 人成班、8 席上限。 |
| 商品详情 | 说明线下教学、现场演练和讲评。预览约定以报名截止时的有效付费席位核对成班，每席由本人签到一次，按实际授课时间和实操点评验收。未成班或机构取消时退回已付席位费用，开课至少提前 24 小时可申请原路全退，临近开课或缺课按已确认条款和凭据复核。 |

Chrome 实测三页、方卡跳转、课程改价与课时和费率同步、添加图集并换封面、最低成班人数高于班额时阻断、报名截止晚于开课时阻断、修改退款小时数后同步计算截止时间，以及 390 像素详情显示。WebApp 和隔离宿主构建通过。入口 `http://127.0.0.1:54183/demo/training-course`。截图与验证脚本在 `E:/Temp/eshop-wk1204-training`。主仓提交 `be508e6`、`e61a314`。未上架，正式服务无需重启。

课程封面由内置图像生成工具生成，文件为 `src/WebApp/wwwroot/images/demo-adult-photography-course.png`。使用提示词「Photorealistic 1:1 square documentary lifestyle photo for an adult beginner smartphone photography workshop in a bright neighborhood teaching studio in China. A casually dressed adult instructor and three adult learners sit around a light wood worktable, one learner demonstrates using a smartphone camera to frame a small ceramic vase and orange on a neutral paper backdrop. Natural sidelight, credible adult skills class, friendly concentration, muted forest green and warm cream, action centered for square marketplace crop. No children, no visible phone text, brands, logos or watermark.」
