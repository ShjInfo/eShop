# 客户端商品卡片、分享链接与预览验收

后续已完成[正式 Catalog 组合接入与 Windows 验收](formal-catalog-bundles.md)：正式页面加载真实组合，单品、组合各加购两次，购物车及右键链接核对通过，全部490项客户端单测通过。此前[独立真实商品卡片验收](windows-real-product-cards.md)保留作历史记录。

本次承接商品详情页提交 `3018020`，在主仓库 `D:\netmaui\eShop` 完成。卡片与网页共用 `src/Shared/ProductDisplay.cs` 的展示规则，以及 `CatalogPreviewData.cs` 的模拟商品和活动日期。地图、店铺搜索、品牌和启动图的其他改动保留在工作区，未纳入本提交。华为云 443 继续搁置。

## 已整理的功能

- 图片完整显示，名称限一行、行尾省略，鼠标悬停可查看完整名称。售价、划线原价和币种同一行，沿用当前币种的汇率及小数位。
- 优惠标签使用“券、组、尝、奖、限折、满减、直降、免单、预告”，悬停显示完整含义；好评度按五星点亮，缺少评分时全灰。
- 活动时间后显示普通天数与小号七段数码管时分秒，活动开始或结束时更新价格及标签；页面隐藏后停止计时。
- 右下角半透明圆形“＋”覆盖显示，悬停变红放大，提示“加入购物车”。真实模式使用现有购物车服务，单品增加一件，组合一次提交 BundleId、组数和版本，保持组合价及成员关系；有规格的商品进入规格选择。
- 商品图片右键“复制商品链接”。链接保留平台、店铺和组合身份，使用配置的商品网关；模拟商品使用含日期的独立预览路由，不把模拟编号当作真实 Catalog 编号。
- Windows Debug 支持进程环境变量 `ESHOP_CATALOG_PREVIEW=1` 打开 8 张模拟卡片。预览复用正式 ProductTemplate，模拟购物车只保存在进程内，显示单品件数、组合组数和展开后的实物件数，不写入真实购物车。

## 与已提交详情页的对应

| 类型 | 路由（网关后缀） | 本机核对结果 |
| --- | --- | --- |
| 平台真实商品 | `/platform-admin-api/share/catalog/products/100` | EcoLite Trekking Poles，79.99 |
| 店铺真实商品 | `/platform-admin-api/share/shops/2/products/1` | 骑行头盔验收商品，199.00 |
| 店铺真实组合 | `/platform-admin-api/share/shops/2/bundles/1` | 头盔1件＋冰爪2件验收组合，299.00 |
| 模拟手表卡片 | `/platform-admin-api/share/preview/2026-11-19/products/100` | 冒险家 GPS 手表，优惠价80.00、划线价100.00 |
| 模拟组合卡片 | `/platform-admin-api/share/preview/2026-11-19/products/107` | 头盔＋冰爪各1件，258.90 |

五条路由均通过本机 `http://localhost:11632` 检查，返回 HTTP 200，名称、价格和身份对应。模拟路由仅在后端 Development 环境提供；日期来自同一份夹具，而非客户端与网页分别生成活动时间。

## 2026-11-19 验收结果

| 检查 | 结果与证据 |
| --- | --- |
| 主仓库全部客户端单测 | [488/488 通过](evidence/client-product-cards/unit-tests.log)，无失败、无跳过；覆盖优惠边界、星级、倒计时、分段金额、平台/店铺/组合加购及三类链接身份 |
| Windows Debug 构建 | [0警告、0错误](evidence/client-product-cards/windows-build.log)，运行路径见[进程记录](evidence/client-product-cards/running-preview.json) |
| Android x64 Debug 构建 | [成功，0错误、3条 XA4301 警告](evidence/client-product-cards/android-build.log)，内容为重复原生库已在 APK 中存在；未安装模拟器或真机 |
| Windows 预览界面 | [8张卡片及可访问性文本](evidence/client-product-cards/gallery.txt)，复核了单行名称、价格同行、标签、星级、倒计时、绝对定位按钮及悬停变红放大 |
| 单品模拟加购 | [单品1件、组合0组、实物1件](evidence/client-product-cards/mock-single.txt) |
| 组合模拟加购 | [单品1件、组合1组、实物3件](evidence/client-product-cards/mock-bundle.txt)，手表、头盔、冰爪各1件 |
| 图片右键复制 → Chrome | [手表实际粘贴地址](evidence/client-product-cards/copied-watch-link.txt)及[组合实际粘贴地址](evidence/client-product-cards/copied-bundle-link.txt)，均来自客户端菜单，不是手工拼接后代替剪贴板验收 |
| Chrome 手表详情 | [可见内容](evidence/client-product-cards/watch-browser.txt)对应手表卡片：图片、80.00/100.00、券组尝奖限折满减、4颗亮星、同一活动截止时间及持续倒计时 |
| Chrome 组合详情 | [可见内容](evidence/client-product-cards/bundle-browser.txt)对应组合卡片：头盔图片、258.90、组标签、5颗亮星及头盔/冰爪各1件 |
| 本机详情路由与图片 | [五类路由名称和价格](evidence/client-product-cards/detail-routes.json)；[两张网页图片 SHA256](evidence/client-product-cards/image-correspondence.json)与卡片资源逐字节一致 |

本轮原生界面加购验证使用模拟预览；真实购物车的服务调用、版本和作用域保护由客户端单测覆盖。真实详情页登录、加购和独立 SQL 核对沿用[上一提交的验收证据](product-share-cart.md)，未将本轮模拟点击记为真实购物车写入。没有下单、支付或手机安装。

## 复现

```powershell
dotnet test --project tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj -p:TargetFramework=net10.0 --artifacts-path artifacts/catalog-merchandising-tests-fixed
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-windows10.0.19041.0 -c Debug -p:RuntimeIdentifier=win-x64 -p:TargetFrameworks=net10.0-windows10.0.19041.0 --artifacts-path artifacts/catalog-promotion-preview
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-android -c Debug -p:RuntimeIdentifier=android-x64 -p:TargetFrameworks=net10.0-android --artifacts-path artifacts/catalog-client-android-check
```

Windows 预览可用下述方式启动，变量只对该子进程生效：

```powershell
$exe = Join-Path (Get-Location) 'artifacts/catalog-promotion-preview/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe'
$preview = [Diagnostics.ProcessStartInfo]::new($exe)
$preview.UseShellExecute = $false
$preview.WorkingDirectory = Split-Path $exe
$preview.Environment['ESHOP_CATALOG_PREVIEW'] = '1'
[Diagnostics.Process]::Start($preview)
```

当前新预览进程已重新构建并启动，Chrome 留在由组合卡片复制的预览详情页，无需重启。上述488项是当前主仓库完整工作区的结果；地图等其他未提交测试和功能仍保留原样。后续在只含本提交的检出中，测试总数应以该检出实际发现的用例为准。
