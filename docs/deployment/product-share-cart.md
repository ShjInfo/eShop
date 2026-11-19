# 商品详情页加购与购物车计数

商品详情页支持游客浏览、注册客户登录后加购。右下角半透明“＋”悬停变红并放大；单品每次增加一件，组合每次增加完整一组，保留成员比例和组合价。需要规格选择的商品提示到 App 操作。

数量提示明确区分“单品 X 件、组合 Y 组，实物共 Z 件”。实物总数 = 单品件数 + 各组合（组数 × 每组成员件数之和），由后端计算。

## 本机验收结论

2026-11-19，主仓库 `D:\netmaui\eShop`，本机网关 `http://localhost:11632`：

- Chrome 真实登录后，单品两次受控点击为 4→5→6 件，组合两次受控点击为 0→1→2 组。
- 数量提示修复后，Chrome 加购组合显示“单品 6 件、组合 3 组，实物共 15 件”；再加购单品显示“单品 7 件、组合 3 组，实物共 16 件”。PostgreSQL 独立读取核对一致，其他客户购物车未变化。
- 平台真实 Basket gRPC 已核对单品数量 0→1；相关自动测试 12/12 通过。
- 验收使用本机专用店铺和已发布测试商品，没有下单或支付。华为云 443 继续搁置，未做公网部署。

本提交包含网页详情、登录加购、计数、所需共享展示组件及后端配置；后续客户端卡片、右键分享入口与预览的对应验收见[客户端商品卡片](client-product-cards.md)。

自动测试复现命令（12 项，另一个需要独立 PostgreSQL 环境的 `RealHostedShares` 集成用例不在此筛选内）：

```powershell
dotnet run --project tests/PlatformAdmin.UnitTests/PlatformAdmin.UnitTests.csproj --artifacts-path artifacts/product-sharing-platform-tests -- --filter '(FullyQualifiedName~ProductSharePageTests|FullyQualifiedName~ProductShareCartTests)&FullyQualifiedName!~RealHostedShares'
```

## 路由、配置及分阶段验收证据

商品详情页使用以下网关路由，保留店铺及商品/组合标识：

- 平台商品：`/platform-admin-api/share/catalog/products/{productId}`。
- 店铺商品：`/platform-admin-api/share/shops/{shopId}/products/{productId}`。
- 店铺组合：`/platform-admin-api/share/shops/{shopId}/bundles/{bundleId}`。

分享页无需登录，只展示已发布商品的公开内容；组合中的任一商品下架后，组合分享页也不可用。图片请求复用页面地址的 `?image=1`，同样检查商品可见性。页面不提供浏览器下单功能。

详情内容右下角提供 26px 半透明圆形加购按钮，悬停变红并放大，提示“加入购物车”。真实商品加购要求注册账号登录；浏览器通过同源身份接口登录后，将访问令牌换成 HttpOnly、SameSite=Strict 的受保护会话 Cookie，不把令牌写入浏览器存储。加购 POST 校验同源命令头与注册身份，客户标识取自已验证的会话。平台商品使用 Basket gRPC；店铺商品使用该店购物车，组合一次提交 BundleId、组数和购物车版本，不拆散组合价。需要规格选择的商品提示使用 App。当前浏览器登录独立于 App 登录。

Development 模拟详情页的按钮只操作当前浏览器标签页的模拟购物车（sessionStorage），组合会加入全部成员及其数量，并显示结果；不会向真实购物车写入模拟商品。`ProductSharing:BasketApiBase` 指向 Basket gRPC 服务，Aspire 自动注入，独立 Development 默认 `http://localhost:5221`，容器默认 `http://basket-api:8080`。

2026-11-19 12:58（北京时间）本机真实后端加购验收通过。仓库为 `D:\netmaui\eShop`，网关 `http://localhost:11632`，使用独立注册账号 `cartaccept_20261119045814`、独立验收店铺 2。商品和组合为该店 PostgreSQL 中已发布的验收数据，不使用 Development 模拟页或模拟购物车。通过真实身份服务登录、交换浏览器会话 Cookie，移除请求中的 Bearer 后，发送与详情页按钮相同的加购 POST；随后经店铺购物车接口及独立 SQL 查询核对持久化结果。此次为真实 HTTP/Cookie 与存储验收，未在 Chrome 中手工登录并点击真实页面。

| 检查 | 实际结果 |
| --- | --- |
| 店铺单品：商品 1，骑行头盔 | 两次加购后数量依次 0 → 1 → 2，只有一条独立商品行 |
| 店铺组合：组合 1，头盔 1 件＋冰爪 2 件 | 两次加购后组数依次 0 → 1 → 2，组合价保持 299 元/组；全部成员及数量比例保留 |
| 组合与单品同时存在 | 独立头盔仍是 2 件；另有组合 2 组，没有覆盖或拆散原单品行 |
| 数据库展开核对 | 头盔共 4 件（独立 2＋组合 2），冰爪共 4 件（2 组×每组 2 件） |
| 平台单品：Catalog 商品 100，EcoLite Trekking Poles | 经分享页加购接口写入真实 Basket gRPC，读取前后数量为 0 → 1；[Catalog 商品核对](evidence/product-share-cart/platform-product.json) |

原始证据：[加购执行日志](evidence/product-share-cart/run.log)、[每一步响应和真实购物车快照](evidence/product-share-cart/result.json)、[独立 SQL 检查](evidence/product-share-cart/persisted-check.log)、[数据库展开商品数量](evidence/product-share-cart/persisted-products.json)。验收结束已清除测试浏览器会话 Cookie；专用测试账号、店铺和购物车记录保留，未修改原有客户购物车。没有执行下单或支付，华为云 443 继续搁置。此次未更改业务代码。

2026-11-19 13:20（北京时间）补充 Chrome 真实页面验收通过。用户在单品页的真实登录弹窗完成登录，页面显示加购成功；密码和令牌未采集。登录交接完成后，页面和 SQL 均显示该客户已有头盔 4 件、组合 0 组，因此保留这份实际基线，再由助手在 Chrome 的单品详情、组合详情各受控点击“＋”两次。未把交接期间的数量变化冒记为一次点击，也未清空已有购物车。

| Chrome 受控步骤 | PostgreSQL 实际单品行 | PostgreSQL 实际组合行 |
| --- | --- | --- |
| 登录交接后基线 | 头盔 4 件 | 0 组 |
| 单品第一次点击 | 头盔 5 件 | 0 组 |
| 单品第二次点击 | 头盔 6 件 | 0 组 |
| 组合第一次点击 | 头盔 6 件 | 1 组 |
| 组合第二次点击 | 头盔 6 件 | 2 组 |

浏览器单品成功提示依次显示购物车 5、6，组合成功提示依次显示 7、8；跨详情页保持登录，没有再次要求登录。独立 SQL 展开后，当前客户实际合计头盔 8 件（单品 6＋组合 2）、冰爪 4 件（2组×2件）。其他客户的原有头盔 2 件及组合 2 组全程未变化。当次验收的成功提示“8件”采用单品数量加组合组数口径（6＋2），并非展开后的实物总数 12；当次验收发现展示文案尚未区分件/组，不能将其作为实物总件数；该问题已在后续数量口径修复中解决。

证据：[登录前基线](evidence/product-share-cart/chrome/baseline.json)、[交接后的受控基线](evidence/product-share-cart/chrome/logged-in.json)、[单品第一次](evidence/product-share-cart/chrome/single-one.json)、[单品第二次](evidence/product-share-cart/chrome/single-two.json)、[组合第一次](evidence/product-share-cart/chrome/bundle-one.json)、[组合第二次](evidence/product-share-cart/chrome/bundle-two.json)、[自动比对结果](evidence/product-share-cart/chrome/verified-result.json)、[Chrome 最终可见文本](evidence/product-share-cart/chrome/chrome-final.txt)。Chrome 保留在真实组合页，未退出用户登录或清除购物车；没有下单、支付、安装 App 或操作华为云 443。本次仅更新验收记录及本机验收辅助脚本，无需重启服务。

2026-11-19 补充修复上述数量提示口径：后端加购响应新增 `singleItemCount`（单品件数）、`bundleGroupCount`（组合组数）、`physicalItemCount`（单品件数＋各组合每组成员件数×组数）；网页明确显示“当前购物车：单品 X 件、组合 Y 组，实物共 Z 件”。原 `count` 字段保留兼容，网页不再将其标为实物件数。平台购物车的组数为 0、实物件数等于单品件数；模拟预览使用独立 v2 缓存保留组结构，采用相同展示口径。

主仓库 `D:\netmaui\eShop` 相关测试 12/12 通过，本机常规 PlatformAdmin.API 已经 Aspire 重建并重启。复用 Chrome 的真实登录会话，加购一组后页面显示“单品 6 件、组合 3 组，实物共 15 件”；再进入单品页加购一件，显示“单品 7 件、组合 3 组，实物共 16 件”。两次浏览器可见提示逐一对照 PostgreSQL 快照，最终展开为头盔 10 件（独立 7＋组合 3）、冰爪 6 件（3组×2件），其他客户购物车保持不变。证据：[受控基线](evidence/product-share-cart/counts/count-baseline.json)、[组合后端快照](evidence/product-share-cart/counts/count-bundle.json)、[单品后端快照](evidence/product-share-cart/counts/count-single.json)、[组合可见提示](evidence/product-share-cart/counts/count-bundle-ui.txt)、[单品可见提示](evidence/product-share-cart/counts/count-single-ui.txt)、[页面与 SQL 自动比对](evidence/product-share-cart/counts/count-verification.json)、[12 项测试](evidence/product-share-cart/counts/unit-tests.log)。Chrome 保留在显示最终新提示的真实单品页，无需用户重启；未下单、支付或操作华为云 443。

Debug 商品预览使用独立的 `/platform-admin-api/share/preview/{yyyy-MM-dd}/products/{id}` 链接，不再将模拟编号当作真实 Catalog 编号。卡片和网页共用 `src/Shared/CatalogPreviewData.cs` 的商品及活动日期，并共用 `ProductDisplay.cs` 的优惠价、标签、星级和倒计时边界计算。预览页明确标注模拟数据，仅在 Development 环境注册，生产环境不提供此路由。详情页的倒计时脚本由同一页面的 `?script=1` 返回，每秒更新，活动开始或结束时重新读取页面以更新价格和标签。

`PlatformAdmin.API` 的 `ProductSharing:CatalogApiBase` 配置指向 Catalog API 根地址（含末尾 `/`，不包含 `api/catalog`）。Aspire 自动注入服务地址；独立 Development 默认通过本机 `11632/catalog-api/`，生产容器默认使用 `http://catalog-api:8080/`。部署拓扑不同时应覆盖此配置。只使用本机网关时，复制的 localhost 链接也仅用于本机验收；对外分享须部署新分享页并使用外部可访问的网关地址。
