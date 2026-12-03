# WK-20261204-09 婚礼摄影商品三页预览

在 `D:\netmaui\eShop` 主仓沿用 S17「摄影摄像」的拍摄分钟和作品份数两项计价，以单摄影师婚礼跟拍做隔离示例。

| 页面 | 布局 |
| --- | --- |
| 店铺上架 | 填写拍摄环节和场地、分钟及单价、精修张数及单价、超时费率、两批交付期限、长边像素和关键画面。图集可添加图片并换封面。 |
| 商汇方卡 | 复用统一方卡，显示 ¥2,680／套、1 名摄影师、480 分钟及 40 张精修 JPG。 |
| 商品详情 | 拍摄 480 分钟 × ¥4、精修 40 张 × ¥19。说明套内环节，以及视频、RAW 源文件和纸质相册不含在套餐内。超时须先确认单价和分钟上限，只按双方确认的完整分钟计费。 |

拍摄结束次日起算，7 个自然日内先发 10 张，15 个自然日内交齐 40 张，先发张数计入总张数。现场由双方核对开拍、结束和已拍环节。照片验收按文件清单核对数量、不重复、JPG 可打开、长边至少 3,000 像素及约定画面。客户可按文件编号提出缺件或质量异议。

Chrome 实测三页打开与方卡跳转。把精修改为 45 张，套餐价同步为 ¥2,775，先发张数等于总张数时保存被拦截。将超时费率改为 ¥5／分钟后，确认 20 分钟的示例变为 ¥100，交齐期限也可同步编辑。另验证更换图集封面及 390 像素手机详情无横向溢出、先看条款。截图与运行脚本在 `E:/Temp/eshop-wk1204-wedding`。实现提交 `842b2e4`，入口 `http://127.0.0.1:54182/demo/wedding-photography`，正式服务无需重启。超时确认、文件交付及验收均在本轮作为预览约定展示，交易和照片存储待接入，未上架。

封面由内置图像生成工具生成，保存为 `src/WebApp/wwwroot/images/demo-wedding-photography.png`。提示词为「Square 1:1 realistic editorial photograph for a Chinese wedding photography service product card. Wide candid view of an intimate modern outdoor Chinese wedding ceremony with a photographer in muted dark clothes in the left foreground, camera raised, and an adult couple in ivory wedding dress and dark suit near a modest white-flower arch in the sunlit middle ground. Natural late afternoon light, soft olive garden and ivory palette, crisp documentary wedding photography, lived-in elegant venue, action and couple centered for thumbnail crop. No readable text, logos, watermarks, or celebrity resemblance. Fictional illustrative wedding portfolio scene.」
