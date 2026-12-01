# 店铺促销活动配置与价格同步

2026-11-19，在主仓库 `D:\netmaui\eShop` 修改、构建和验证。本次提交包含促销配置、价格与展示同步、回归测试及验收记录；地图、品牌、既有店铺搜索及其他工作保留在工作区，未纳入提交。华为云443继续搁置，未安装手机包。

## 后台入口

在 Windows 版“经营 → 促销活动”中提供：

| 标签 | 后台项目 | 保存与执行方式 |
| --- | --- | --- |
| 券 | 优惠券管理 | 复用现有券码、启停和减价管理；商品活动页可设置本商品是否允许用券 |
| 组 | 组 · 组合优惠 | 打开现有组合管理，可设置成员数量和组合总价，保持独立组合身份 |
| 满减 | 满减活动（满件阶梯价） | 设置多档起购数量、每件单价，写入 `QuantityPrices` |
| 限折 | 限时折扣 | 输入折数，如8表示8折；写入百分比减价20，不改基础售价 |
| 直降 | 直降活动 | 输入店铺币种的减价金额，写入固定金额优惠 |
| 免单 | 免单活动 | 写入百分比减价100，生效期间优惠单价为0 |
| 预告 | 活动预告 | 设置未来开始的限时优惠，开始前展示预告与倒计时，开始后按优惠计算 |
| 尝 | 尝 · 试用活动 | 保存先尝后买／满意后付款方式及必填活动规则 |
| 奖 | 奖 · 购买抽奖 | 保存参与标识及必填的参与条件、次数、奖品、开奖时间等规则 |

限折、直降、免单是同一商品限时活动的互斥方式；预告由同一活动的开始时间决定，避免重复叠加。满减沿用之前“满3件优惠”的数量阶梯价语义，不是订单满金额立减。星级来自评价，继续保留商品评价入口，商家不能通过活动填写好评星数。

页面先选择店铺商品，再点“配置活动”。可按商品名称搜索、分页、删除阶梯档位、取消编辑；只有店铺管理者可进入可编辑状态，实际写入仍受现有后端管理权限约束。关闭限时活动会移除 `Offer`；删除所有阶梯档位关闭满件优惠。

## 价格与展示同步

活动复用商品的 `Variants` JSON配置，无需新增数据库表。提交前重新读取该商品，保留最新的说明、基础价、上下架、属性、组合和其他商品字段，再经现有商品保存接口提交。后端继续统一校验时间、金额、阶梯和属性合法性。

价格顺序为：符合购买数量的阶梯单价（否则基础价）→规格及属性组合加减价→有效期内限折／直降／免单→适用优惠券。固定减价最低为0，百分比金额按既有4位小数规则处理。组合总价继续使用现有组合价格，不把组合成员的单品活动重复叠加到组合总价。

客户端卡片和真实网页详情均读取新配置中的尝、奖及规则；限时活动到期或开始时按现有倒计时刷新。保存商品活动或组合后，通知同店 Catalog 缓存失效，返回 Catalog 时读取新价格；其他店铺缓存不因此刷新，保存之前发出的旧请求也不能覆盖新结果。

新增可选字段 `TrialMode`、`TrialTerms`、`HasPurchaseLottery`、`LotteryTerms`。普通商品编辑器保留这些字段，后端也会合并旧客户端未提供的字段，避免再次编辑商品时清掉活动。

尝、奖本次支持配置、持久化及商品展示，不包含试用授信、延期扣款、抽奖执行或发奖。结算和支付流程仍沿用原有规则，编辑页有对应说明；没有替真实商品任意设置优惠幅度或发布活动。

## 验证

- Windows正式后台已打开新菜单和活动编辑页，读取本机已登录店铺及真实商品；检查了限时优惠开关、折扣方式、日期时间、阶梯、尝、奖和保存控件。没有在真实商品上提交临时优惠。见[活动编辑页](evidence/shop-promotions/editor-ui.txt)、[限时活动控件](evidence/shop-promotions/timed-offer-ui.txt)。
- 本机 PostgreSQL 独立测试库的相关后端测试9/9通过，无失败、无跳过：活动及阶梯持久化、旧客户端字段保留、无效规则拒绝、真实购物车数量／规格／限时优惠／优惠券定价，及分享页回归。见[后端测试摘要](evidence/shop-promotions/backend-tests.log)。
- 一次额外的既有 `RealHostedSharesSeparateShopsAndRejectUnpublishedBundleParts` 测试长时间未结束，该轮已中断，不记为通过；后续9项相关回归明确排除了该项。中断测试的独立临时库已确认不存在。
- 本机 `platform-admin-api` 已通过 Aspire 的 `rebuild` 重建并重启，新进程来自主仓库 `artifacts/bin/PlatformAdmin.API/debug/PlatformAdmin.API.exe`，网关 `/platform-admin-api/health` 返回HTTP 200。

主仓库完整工作区的客户端测试[501/501通过，0失败、0跳过](evidence/shop-promotions/client-tests.log)，包括同店促销保存后Catalog缓存失效、其他店铺缓存保留的回归。该工作区包含尚未提交的地图等功能及测试；单独检出本提交时，用例总数以实际发现的用例为准。最终Windows构建[0警告、0错误](evidence/shop-promotions/windows-build.log)，实际进程25948来自主仓库的 `artifacts/shop-promotions-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，见[进程记录](evidence/shop-promotions/windows-process.json)及[最终后台页面](evidence/shop-promotions/final-window.txt)。本机开发构建需要配套重建后端，新字段才能完整保存；已经对正在使用的本机后端执行了该步骤，见[健康检查记录](evidence/shop-promotions/backend-health.json)。

```powershell
dotnet test --project tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj -p:TargetFramework=net10.0 --artifacts-path artifacts/catalog-merchandising-tests-fixed --no-restore
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-windows10.0.19041.0 -c Debug -p:RuntimeIdentifier=win-x64 -p:TargetFrameworks=net10.0-windows10.0.19041.0 --artifacts-path artifacts/shop-promotions-windows
aspire resource platform-admin-api rebuild --apphost src/eShop.AppHost/eShop.AppHost.csproj --non-interactive
```

后端回归需在本机测试进程配置 `ESHOP_TEST_PLATFORM_CONNECTION`，连接可创建独立临时测试库的本机PostgreSQL；凭据不写入仓库。使用的筛选命令如下：

```powershell
dotnet run --project tests/PlatformAdmin.UnitTests/PlatformAdmin.UnitTests.csproj --artifacts-path artifacts/shop-promotions-platform-tests -- --filter '(FullyQualifiedName~PromotionConfigurationTests|FullyQualifiedName~ProductVariantAndQuantityPricesRoundTripAndRejectInvalidUpdates|FullyQualifiedName~HostedProductPricingUsesQuantityAttributesOfferAndCouponInOrder|FullyQualifiedName~ProductSharePageTests)&FullyQualifiedName!~RealHostedShares'
```

## 2026-11-20：全部优惠配置核查与独立模拟演示

按本轮确认，先完成配置和展示，试用履约、满意后付款的实际扣款及抽奖发奖后续实施。核查现有后台已覆盖券、组、满减、限折、直降、免单、预告、尝、奖；本轮在活动编辑页补充「券 · 优惠券管理」「组 · 组合优惠管理」快捷入口，跳转携带当前店铺ID，非管理者不能执行。星级仍来自评价，不作为商家可填的促销字段。

新增 Windows Debug 独立演示入口，只在显式构建属性 `EshopPromotionDemo=true` 时启用。运行时配置开关仅写入该演示产物，普通构建和Release不自动进入演示。界面显著标记模拟数据，不登录、不修改角色、不写真实商品或购物车。

四件基础价100元的模拟商品分别展示8折80元、直降15元后85元、免单0元、明天开始的8折预告（开始前100元）。每件均包含可用券、组合可用、满3件85元／满10件70元、尝规则、奖规则及模拟评价4.6分；限折、直降、免单、预告不会伪装成同一商品同时生效。组合说明为手表1件＋头盔1件、整组160元，券码示例DEMO10减10元；这些为演示说明，不是发布到真实后台的券或组合。

演示使用正式 ProductTemplate、CatalogItemView、ShopPromotionsView 和 ShopPromotionsViewModel。可进入模拟后台配置并保存，再返回预览查看；保存仅在本进程内存生效，关闭后丢弃。后台页中的券／组快捷入口在演示中显示模拟规则，普通应用中进入正式管理页。三栏详情只读，支持型号选价，不切店、不加购。另将缩略图列对齐顶部，避免长促销说明把缩略图推到图片中部。

验证：完整客户端单测534/534通过，后台相关回归6/6通过，均0失败、0跳过；Windows Debug构建0警告、0错误。后端回归在独立临时PostgreSQL库验证持久化、旧客户端字段保留、无效活动拒绝及阶梯／规格／限时优惠／券计价，完成后清理临时库。本轮未重启真实店铺后端或发布真实促销。

[客户端测试](evidence/promotion-full-demo/client-tests.txt)、[后端测试](evidence/promotion-full-demo/backend-tests.txt)、[Windows构建](evidence/promotion-full-demo/windows-build.txt)、[运行路径及哈希](evidence/promotion-full-demo/metadata.json)。[全优惠总览](evidence/promotion-full-demo/all-offers-overview.jpg)、[模拟后台全部配置](evidence/promotion-full-demo/backend-all-options.jpg)、[模拟保存成功UI树](evidence/promotion-full-demo/backend-save.txt)。详情与选型截图同存该证据目录。

复现构建（主仓库）：

```powershell
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-windows10.0.19041.0 -c Debug -p:RuntimeIdentifier=win-x64 -p:TargetFrameworks=net10.0-windows10.0.19041.0 -p:EshopPromotionDemo=true --artifacts-path artifacts/promotion-full-demo-windows
```

运行 `artifacts/promotion-full-demo-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`。需要使用正式本机后端时，应运行普通构建，不带此演示属性。地图、品牌等其他改动保留，真机未安装，华为云443继续搁置。本轮未提交。

本轮视觉复验还补充了详情页数码倒计时的74×18尺寸，使其与卡片保持一致，避免GraphicsView零尺寸不可见。实测标准基础价100元、升级款加价50元、活动8折时，选升级款显示120元，划线价150元；预览加购与店铺购物车保持禁用。

2026-11-20 后续：按用户选择在全优惠模拟店新增‘进入模拟店铺商品详情’入口，展示与店内详情相同的整页白底布局，默认选标准款80元，保留店铺顶栏及图片下优惠说明。模拟加购仅显示提示、不写真实购物车；未模拟登录客户，顶栏购物车保持禁用。Windows构建0警告0错误，已打开并停留供调整；见 [店内详情截图](evidence/promotion-full-demo/shop-detail-standard.jpg) 和 [本轮运行信息](evidence/promotion-full-demo/shop-detail-metadata.json)。
