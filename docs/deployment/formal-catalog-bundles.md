# 正式 Catalog 组合商品接入与 Windows 验收

日期：2026-11-19（北京时间）。修改、构建、测试和实际运行均来自主仓库 `D:\netmaui\eShop`。本机网关为 `http://localhost:11632`，验收账号为 `shjinfo`，店铺为 2。华为云443继续搁置，没有安装手机包。

## 正式页面行为

`CatalogViewModel.LoadShopPageAsync` 在店铺商品首屏同时读取可购买且有成员的组合，交给正式 `CatalogView` 的 `ProductTemplate` 展示，使用正式 `AddCatalogToCartCommand` 和 `CatalogQuickAddService` 加购。

- 组合使用独立 `Bundle.Id`，卡片的单品编号为0，避免单品1与组合1冲突；分享链接、加购仍携带真实组合编号。
- 组合只在首屏追加，不占后端单品分页数量；追加单品页不会重复组合，也不会提前结束分页。
- 名称搜索会过滤组合名称。分类、品牌筛选时不混入缺少相应元数据的组合；指定单品查询也不会混入组合。
- 保留当前客户和店铺作用域校验，切换店铺或账号后的过期请求不会发布到新上下文。组合卡片主体进入该店结算入口，避免将组合编号当作单品编号。

## 正式 Windows 页面验收

通过 Debug 验收启动入口进入实际 `AppShell → CatalogView`，复用已登录会话，再使用正式页面的店铺搜索和“进店”按钮选择验收店。页面显示两张真实单品卡和一张真实组合卡，未使用独立卡片网格代替正式页面。每次点击后独立读取 PostgreSQL 核对。

头盔单品199元；组合299元，每组含头盔1件、冰爪2件。保留原购物车，单品、组合各点击两次：

| 数据库采集时间（北京时间） | 操作 | 独立单品件数 | 组合组数 | 展开实物件数 |
| --- | --- | --- | --- | --- |
| 14:18:10 | 基线 | 9 | 5 | 24 |
| 14:26:31 | 单品第一次 | 10 | 5 | 25 |
| 14:27:32 | 单品第二次 | 11 | 5 | 26 |
| 14:28:37 | 组合第一次 | 11 | 6 | 29 |
| 14:30:17 | 组合第二次 | 11 | 7 | 32 |

从正式页顶栏打开实际 `BasketView`，显示独立头盔11件、2189元，组合7组、2093元，合计4282元。购物车页脚的“2”表示两条购物车行；顶栏数量18为11件＋7组。展开实物为头盔18件、冰爪14件，共32件，其他客户购物车未变化。返回正式 Catalog 后仍为三张卡，没有重复追加组合。

证据：[正式Catalog可见内容](evidence/formal-catalog-bundles/catalog-ui.txt)、[正式购物车可见内容](evidence/formal-catalog-bundles/basket-ui.txt)、[逐次数量与客户隔离比对](evidence/formal-catalog-bundles/verification.json)、[数据库基线](evidence/formal-catalog-bundles/formal-before.json)、[最终数据库快照](evidence/formal-catalog-bundles/formal-bundle-2.json)。四次中间快照保存在同一证据目录。

## 正式卡片图片右键链接

两条地址均在正式 Catalog 的对应卡片图片上右键“复制商品链接”，粘贴到 Chrome 地址栏打开，没有手工改写地址。

| 卡片 | 实际复制链接 | Chrome 核对 |
| --- | --- | --- |
| 头盔单品 | `http://localhost:11632/platform-admin-api/share/shops/2/products/1` | 头盔名称、199.00价格对应 |
| 头盔1件＋冰爪2件组合 | `http://localhost:11632/platform-admin-api/share/shops/2/bundles/1` | 组合名称、299.00价格、头盔×1和冰爪×2对应 |

证据：[单品粘贴地址](evidence/formal-catalog-bundles/copied-single-link.txt)、[单品网页内容](evidence/formal-catalog-bundles/single-browser.txt)、[组合粘贴地址](evidence/formal-catalog-bundles/copied-bundle-link.txt)、[组合网页内容](evidence/formal-catalog-bundles/bundle-browser.txt)。测试商品未配置真实图片，沿用占位；本次不将缺图外观计为通过。

## 回归与运行程序

主仓库完整工作区的全部客户端单测 **490/490通过，0失败、0跳过**，覆盖组合与单品同编号、分页、名称搜索和客户作用域。现有店铺上下文测试的 HTTP 替身补齐组合接口空数组响应。Windows Debug 构建 **0警告、0错误**。工作区包含其他尚未提交的地图、店铺搜索及相关测试；本次提交按修改块排除这些内容，单独检出本提交时用例总数以该检出实际发现的用例为准。

```powershell
dotnet test --project tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj -p:TargetFramework=net10.0 --artifacts-path artifacts/catalog-merchandising-tests-fixed --no-restore
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-windows10.0.19041.0 -c Debug -p:RuntimeIdentifier=win-x64 -p:TargetFrameworks=net10.0-windows10.0.19041.0 --artifacts-path artifacts/catalog-formal-windows
```

实际运行程序为 `D:\netmaui\eShop\artifacts\catalog-formal-windows\bin\ClientApp\debug_net10.0-windows10.0.19041.0_win-x64\ClientApp.exe`，进程26888，见[进程记录](evidence/formal-catalog-bundles/running-process.json)、[单测摘要](evidence/formal-catalog-bundles/unit-tests.log)、[构建摘要](evidence/formal-catalog-bundles/windows-build.log)。启动子进程使用 `ESHOP_CATALOG_LIVE_ACCEPTANCE=1`、`ESHOP_CATALOG_FORMAL_ACCEPTANCE=1`、`ESHOP_CATALOG_LIVE_SHOP=2`；没有向进程传入口令或令牌。

验收后正式 Catalog 和真实组合详情页保持打开，未清空购物车、退出登录或下单支付。本次提交整理组合接入、Debug验收入口、回归测试及验收证据；地图、品牌及其他既有工作保留在工作区。之前[独立卡片网格验收](windows-real-product-cards.md)的“正式Catalog尚未加载组合”限制已由本次修复和正式页面验收覆盖。
