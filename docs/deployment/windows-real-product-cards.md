# Windows 真实商品卡片与本机后端验收

后续状态：已完成[正式 Catalog 组合接入与整页验收](formal-catalog-bundles.md)。下文保留此前独立卡片网格的历史结果，“尚未将组合加入正式 Catalog”的限制已修复。

日期：2026-11-19，北京时间。操作、构建及运行均在主仓库 `D:\netmaui\eShop`；本机网关 `http://localhost:11632`，身份服务 `https://localhost:5243`，专用验收店铺 2。

## 验收入口与范围

当时检查发现常规 `CatalogViewModel.LoadShopPageAsync` 仅加载单品，尚未将后端组合列表加入正式 Catalog。因此本轮增加了显式启用的 Windows Debug 真实数据验收入口 `ESHOP_CATALOG_LIVE_ACCEPTANCE=1`，未将这次结果记作“正式 Catalog 整页组合流程验收通过”。

该入口使用正式 `ProductTemplate`，通过实际注册的 `IShopWorkspaceService`、`IStoreCommerceService`（`ShopRegistrationService`）加载已发布单品和可购买组合；加购复用正式 `CatalogQuickAddService`，以当前客户作用域保护写入。没有使用模拟商品、模拟服务或模拟购物车，也没有用 HTTP 脚本代替 Windows 点击。登录由用户在 Windows 窗口完成，未采集密码或令牌。

入口仅在 Debug/Windows 编译，普通启动和 Release 不启用。地图、品牌及其他未提交工作保持原样；本轮入口代码与记录未自动提交。当前测试商品未配置商品图片，卡片使用默认占位图，图片外观未作为真实商品图验收。

## 四次受控点击与真实购物车

登录后保留原购物车，不清空。基线为独立头盔7件、组合3组；每组包含头盔1件、冰爪2件，组合价299元。每次点击后重新读取后端购物车，并保存该次变更前、后的响应。

| 阶段 | 单品件数 | 组合组数 | 展开实物件数 | 购物车版本 |
| --- | --- | --- | --- | --- |
| 基线 | 7 | 3 | 16 | 10 |
| 单品第一次 | 8 | 3 | 17 | 11 |
| 单品第二次 | 9 | 3 | 18 | 12 |
| 组合第一次 | 9 | 4 | 21 | 13 |
| 组合第二次 | 9 | 5 | 24 | 14 |

独立 PostgreSQL 查询再次核对最终为头盔14件（独立9＋组合5）、冰爪10件（5组×2），共24件；组合成员比例和299元组合价未改变，其他客户购物车未变化。

证据：[Windows 最终可见文本](evidence/windows-real-product-cards/windows-final-ui.txt)、[四次逐步自动比对](evidence/windows-real-product-cards/step-verification.json)、[独立 SQL 比对](evidence/windows-real-product-cards/sql-verification.json)、[SQL 初始快照](evidence/windows-real-product-cards/windows-live-before.json)、[SQL 最终快照](evidence/windows-real-product-cards/windows-live-final.json)。原始购物车响应：

- [基线](evidence/windows-real-product-cards/baseline.json)
- 单品第一次：[之前](evidence/windows-real-product-cards/single-1-before.json)、[之后](evidence/windows-real-product-cards/single-1-after.json)
- 单品第二次：[之前](evidence/windows-real-product-cards/single-2-before.json)、[之后](evidence/windows-real-product-cards/single-2-after.json)
- 组合第一次：[之前](evidence/windows-real-product-cards/bundle-1-before.json)、[之后](evidence/windows-real-product-cards/bundle-1-after.json)
- 组合第二次：[之前](evidence/windows-real-product-cards/bundle-2-before.json)、[之后](evidence/windows-real-product-cards/bundle-2-after.json)

## Windows 图片右键复制 → Chrome

两条地址均通过真实卡片图片右键“复制商品链接”，再在 Chrome 地址栏粘贴并打开，没有手工替换剪贴板地址。

| 卡片 | 实际复制地址 | Chrome 核对 |
| --- | --- | --- |
| 头盔单品 | `http://localhost:11632/platform-admin-api/share/shops/2/products/1` | 同一店铺、头盔名称和199.00价格 |
| 头盔1件＋冰爪2件组合 | `http://localhost:11632/platform-admin-api/share/shops/2/bundles/1` | 同一店铺、299.00组合价、头盔×1及冰爪×2 |

证据：[单品粘贴地址](evidence/windows-real-product-cards/copied-single-link.txt)、[单品网页内容](evidence/windows-real-product-cards/single-browser.txt)、[组合粘贴地址](evidence/windows-real-product-cards/copied-bundle-link.txt)、[组合网页内容](evidence/windows-real-product-cards/bundle-browser.txt)。组合网页对无图测试数据出现图片加载占位异常，本次不将其算作图片展示通过；名称、价格及成员核对通过。

## 运行状态

Windows Debug 构建[0警告、0错误](evidence/windows-real-product-cards/windows-build.log)，实际进程路径见[运行记录](evidence/windows-real-product-cards/running-process.json)。新入口进程位于 `artifacts/catalog-live-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，主仓库构建已对应实际运行程序。

启动该进程时，仅向子进程设置 `ESHOP_CATALOG_LIVE_ACCEPTANCE=1`、`ESHOP_CATALOG_LIVE_SHOP=2` 和 `ESHOP_CATALOG_LIVE_EVIDENCE=D:\netmaui\eShop\artifacts\windows-real-card-acceptance`。验收后窗口保留在实际购物车结果，Chrome 保留在真实组合详情页，未退出用户登录、清除购物车或执行下单/支付。没有安装手机包；华为云443继续搁置。
