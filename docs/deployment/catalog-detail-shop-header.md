# 商品详情所属店铺顶栏与本店购物车

2026-11-20，在主仓库 `D:\netmaui\eShop` 实施并整理提交。提交范围为详情店铺顶栏、本店购物车锁店与数量同步、相关测试及本验收记录；地图、品牌与既有店铺搜索工作保留在工作区。华为云443继续搁置，本轮未安装手机包。

## 行为

- 商品详情使用固定顶栏显示返回、所属店铺logo、名称、当前客户和本店购物车数量。顶栏位于滚动内容之外，查看促销说明时不会消失。
- 店铺身份从打开详情时的商品及当前店铺生成快照，logo沿用本店装修logo与主题色；未上传logo时使用店名首字占位。切换全局店铺不会将旧商品详情改成另一家店的品牌。
- 购物车入口仅对当前已登录且客户／店铺作用域仍有效的店铺详情启用。身份变化后清除旧数量并禁用旧入口；错店的顶栏数据不能启用当前商品购物车。
- 点击顶栏购物车先关闭详情浮层，再以明确的 `shopId` 与 `lockShop=true` 打开现有 `StoreCheckout` 可编辑购物车。该模式只加载所属店铺，隐藏换店列表，拒绝切换其他店铺；本店不存在时不回退到其他店铺。
- 原有增减数量、删除、组合整组编辑、规格和服务端版本校验继续由本店购物车实现。更新后的本店数量写回当前客户上下文，供列表与重新打开的详情显示；过期账号响应不能发布数量。
- 详情币种读取所属店铺配置。平台目录中尚无店铺身份的商品保留平台标题，不伪造店铺身份或启用本店购物车。

## 验证

完整主仓库工作区客户端单测513/513通过，无失败、无跳过；覆盖品牌快照、错店数据、上下文变化禁用入口、数量同步、锁店编辑与店铺缺失。工作区包含其他未提交功能及测试，单独检出的测试总数以实际发现为准。Windows Debug构建0警告、0错误。

```powershell
dotnet test --project tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj -p:TargetFramework=net10.0 --artifacts-path artifacts/catalog-merchandising-tests-fixed --no-restore
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-windows10.0.19041.0 -c Debug -p:RuntimeIdentifier=win-x64 -p:TargetFrameworks=net10.0-windows10.0.19041.0 --artifacts-path artifacts/catalog-shop-header-windows
```

## Windows 与本机后端实测

使用已登录的本机测试账号，在正式 Catalog 中进入店铺2「详情加购本机验收店 20261119045645」，双击真实骑行头盔打开详情。固定顶栏显示该店名称、当前客户与本店购物车18；该店未上传logo，实际显示主题色底的「详」字占位。本轮未对上传logo的店铺另做界面验收，logo来源与快照由单测覆盖。

点击「本店购物车」进入该店的可编辑购物车，店铺选择列表隐藏。头盔原为11件，组合为7组；单击头盔「加一」后服务端返回12件、组合仍7组，返回列表再打开详情，顶栏数量同步为19。随后从详情再次进入本店购物车，单击头盔「减一」，核对恢复为11件、组合7组、商品小计4282元；重新打开详情后数量恢复18。原购物车内容已恢复，没有提交订单或支付。窗口最终停留在更新后的商品详情，供查看效果。

验收时实际运行程序路径为 `D:\netmaui\eShop\artifacts\catalog-shop-header-windows\bin\ClientApp\debug_net10.0-windows10.0.19041.0_win-x64\ClientApp.exe`，进程42368；对应本轮主仓库构建。提交没有变更验收后的程序代码，仍在运行的该验收版本无需因本次提交重新启动。

证据：

- [初次详情顶栏](evidence/catalog-detail-shop-header/detail-header-ui.txt)、[锁定本店购物车](evidence/catalog-detail-shop-header/locked-cart-ui.txt)
- [单品增加到12件](evidence/catalog-detail-shop-header/cart-single-increased.txt)、[详情数量19](evidence/catalog-detail-shop-header/detail-count-increased.txt)
- [恢复原购物车](evidence/catalog-detail-shop-header/cart-restored.txt)、[详情数量恢复18](evidence/catalog-detail-shop-header/detail-count-restored.txt)
- [单测摘要](evidence/catalog-detail-shop-header/tests-summary.txt)、[构建摘要](evidence/catalog-detail-shop-header/build-summary.txt)、[运行进程](evidence/catalog-detail-shop-header/running-process.json)

## Android 模拟器与本机后端补充验收（2026-11-20）

在同一主仓库工作区构建并仅安装到 API 36 x86_64 模拟器 `emulator-5554`。独立 Debug 包 `cn.jieshanghui.app.emulatordetail`，版本1.0.16／116，调试签名；未安装真机，原正式包保留。构建0错误、3个既有 XA4301 原生库重复警告，见[构建摘要](evidence/catalog-detail-shop-header/android/build-summary.txt)及[安装信息](evidence/catalog-detail-shop-header/android/installed-package.txt)。[元数据](evidence/catalog-detail-shop-header/android/metadata.json)记录主仓库、提交、实际APK路径及SHA256。

使用此前客户／店铺上下文验收的两家本机独立验收店，平台API为本机50861，身份服务5223；模拟器经 `10.0.2.2:11636` 的临时本机转发访问真实服务，不使用模拟商品或模拟购物车。专用普通客户账号为 `d044409`，两店分别准备A店商品2件、B店商品5件作为测试基线。既有Bob账号有A店收银员授权，因此未作为最终普通客户验收账号。

临时Debug驱动调用正式页面导航、进店、详情及购物车命令，在运行中的页面、客户上下文和真实后端响应之间核对结果；每个检查点通过ADB保存截图和UI树。驱动仅通过本地测试配置启用，验收后配置及临时口令文件已移除，源码启动钩子已恢复，未留下业务代码修改。最终有效运行日志见[android-run.txt](evidence/catalog-detail-shop-header/android/android-run.txt)。

| 检查 | 实际结果 |
| --- | --- |
| 所属店铺顶栏 | A、B店详情分别显示正确店名、客户名和本店角标。两店未上传logo，显示主题色底的「验」字占位；未将其记作上传logo图片验收。 |
| B店编辑与同步 | 商品数量5→6→5，客户上下文、Catalog角标及重新打开详情的角标同步5→6→5；A店保持2件。 |
| A店编辑与同步 | 商品数量2→3→2，客户上下文、Catalog角标及重新打开详情的角标同步2→3→2；B店保持5件。 |
| 锁店编辑 | 购物车仅包含选定店铺，隐藏换店列表；向页面命令传入另一店铺也不能切换当前购物车。 |
| 旧详情作用域失效 | 打开详情后切换客户上下文中的店铺，旧详情保留原店品牌，清除角标并禁用购物车；执行旧入口命令仍停在旧详情，不进入另一店购物车。 |
| 切回及恢复 | 按B→A→B进店，最终B店详情角标5；两店商品和数量与测试前快照相同。 |
| 原生触摸补验 | ADB实际点击B店详情顶栏购物车，再点击可见的「加一」「减一」。后台独立查询确认B店5→6→5、A店始终2，返回Catalog角标5。 |

后台快照：[测试前](evidence/catalog-detail-shop-header/android/backend-before.json)、[实际触摸加一后](evidence/catalog-detail-shop-header/android/native-backend-increased.json)、[最终恢复](evidence/catalog-detail-shop-header/android/backend-after.json)。测试前后服务端revision因正常编辑而增长，商品身份、规格和数量恢复；没有提交订单、执行支付或更改职员权限。

主要截图及同名XML UI树保存在 `evidence/catalog-detail-shop-header/android/`：

- [A店详情角标2](evidence/catalog-detail-shop-header/android/shop1-detail-before.png)、[增加后角标3](evidence/catalog-detail-shop-header/android/shop1-detail-increased.png)
- [B店详情角标5](evidence/catalog-detail-shop-header/android/shop2-detail-before.png)、[增加后角标6](evidence/catalog-detail-shop-header/android/shop2-detail-increased.png)、[切回B店角标5](evidence/catalog-detail-shop-header/android/final-shop2-detail.png)
- [A店旧详情入口失效](evidence/catalog-detail-shop-header/android/shop1-stale-detail-disabled.png)、[B店旧详情入口失效](evidence/catalog-detail-shop-header/android/shop2-stale-detail-disabled.png)
- [实际触摸前的编辑按钮](evidence/catalog-detail-shop-header/android/native-cart-controls.png)、[实际加一后6件](evidence/catalog-detail-shop-header/android/native-cart-increased.png)、[实际减一恢复5件](evidence/catalog-detail-shop-header/android/native-cart-restored.png)、[返回Catalog角标5](evidence/catalog-detail-shop-header/android/native-catalog-restored.png)

本次仅验收Catalog、详情及购物车，最终验收入口直接进入Catalog。准备阶段默认进入MAP时出现过定位权限弹窗与ANR，本轮没有将冷启动或地图流畅性列为通过项。地图、品牌等既有未提交工作保持原样；华为云443继续搁置。验收结束时模拟器运行本轮独立验收包，本次文档与证据提交无需重新安装或重启应用。

## Android 真实上传店铺 logo 补验（2026-11-20）

本轮在主仓库 `D:\netmaui\eShop` 继续验收，复用模拟器 `emulator-5554` 已安装的独立Debug 116包，没有重新打包或安装真机。针对本机独立验收店1、2，经正常店铺装修接口分别上传蓝底白字A、橙底白字B两张PNG；服务端生成不同的512×512图片资产。公告、封面、主题色和推荐商品保持原值，两张测试logo按用户要求保留。图片为后台真实保存并下载的店铺logo，替代上一轮的店名首字占位。

经用户明确授权，本机验收店主 `alice` 的 `ShopAdministrator` 角色于09:07:07临时补回，上传结束后09:07:10立即移除。随后核对数据库角色恢复为仅 `Registered`，重新登录访问两店装修编辑接口均返回403。普通客户验收账号 `d090749` 仅有 `Registered` 角色；没有将临时店主权限用于客户端购物车验收。见[权限恢复时间记录](evidence/catalog-detail-shop-header/android-logo/role-restoration.txt)、[恢复后的角色](evidence/catalog-detail-shop-header/android-logo/role-after.txt)及[接口与客户角色复核](evidence/catalog-detail-shop-header/android-logo/permission-after.json)。

最终有效模拟器检查在北京时间09:08:15–09:10:04完成，原日志使用UTC时间，见[运行日志](evidence/catalog-detail-shop-header/android-logo/android-run.txt)。流程为B→A→B，沿用正式进店、详情和本店购物车命令，并读取真实后端响应：

| 场景 | logo与店名 | 本店购物车及隔离结果 |
| --- | --- | --- |
| B店详情与编辑 | 橙底B，验收 B 店 | 数量及客户上下文、列表、详情角标5→6→5；A店保持2。 |
| 切到A店详情与编辑 | 蓝底A，验收 A 店 | 数量及角标2→3→2；B店保持5。 |
| 再次返回B店 | 橙底B，验收 B 店 | 角标5，没有沿用A店图片、店名或数量。 |
| 旧详情打开期间切店 | 保留原详情的logo和店名 | 原详情角标清除，购物车入口禁用；执行旧入口命令也不能打开另一店购物车。 |
| 图片资产访问隔离 | 两个不同logoKey、不同SHA256 | 用A店图片标识访问B店图片接口返回404，反向同样404。 |

已人工检查A、B详情截图，同时结合UI树定位「所属店铺 Logo」图像，在7个详情截图中核对实际图像区域的颜色、店名、角标及购物车可用状态；A店为 `#1E3A8A`，B店为 `#C2410C`，均通过。见[截图验证结果](evidence/catalog-detail-shop-header/android-logo/screen-verification.json)。

- [A店原始上传图](evidence/catalog-detail-shop-header/android-logo/shop1-logo-upload.png)、[服务端A店图片](evidence/catalog-detail-shop-header/android-logo/shop1-logo-served.png)、[A店详情2件](evidence/catalog-detail-shop-header/android-logo/shop1-detail-before.png)、[增加后3件](evidence/catalog-detail-shop-header/android-logo/shop1-detail-increased.png)
- [B店原始上传图](evidence/catalog-detail-shop-header/android-logo/shop2-logo-upload.png)、[服务端B店图片](evidence/catalog-detail-shop-header/android-logo/shop2-logo-served.png)、[B店详情5件](evidence/catalog-detail-shop-header/android-logo/shop2-detail-before.png)、[增加后6件](evidence/catalog-detail-shop-header/android-logo/shop2-detail-increased.png)、[切回B店5件](evidence/catalog-detail-shop-header/android-logo/final-shop2-detail.png)
- [A店旧详情禁用](evidence/catalog-detail-shop-header/android-logo/shop1-stale-detail-disabled.png)、[B店旧详情禁用](evidence/catalog-detail-shop-header/android-logo/shop2-stale-detail-disabled.png)；所有运行截图均附同名XML UI树。
- [装修设置前快照](evidence/catalog-detail-shop-header/android-logo/storefront-before.json)、[设置后图片标识与哈希](evidence/catalog-detail-shop-header/android-logo/storefront-after.json)、[购物车测试前](evidence/catalog-detail-shop-header/android-logo/backend-before.json)、[最终恢复](evidence/catalog-detail-shop-header/android-logo/backend-after.json)、[运行元数据](evidence/catalog-detail-shop-header/android-logo/metadata.json)

两店测试购物车已恢复为A店2件、B店5件，未提交订单或执行支付。临时客户端配置和口令文件已清除；本轮未改业务代码。验收结束时模拟器停在B店详情。本次仅提交验收文档、截图及日志等证据，无需因本次提交重装或重启应用。地图、品牌等既有工作继续保留，华为云443继续搁置。

## Windows 真实上传店铺 logo 补验（2026-11-20）

在主仓库 `D:\netmaui\eShop` 继续使用上述 Windows Debug 程序，实际进程仍为42368，[程序路径与启动时间](evidence/catalog-detail-shop-header/windows-logo/running-process.json)已复核。本轮只进行界面验收和文档整理，未改业务代码、重新构建或安装真机。复用 Android 轮次已上传并保留的两张真实 logo，没有再次修改装修配置或 alice 的角色。

经 Windows「我的 → 设置」，将商品、订单网关从 `http://localhost:11632` 调整为本机验收转发 `http://127.0.0.1:11636`；身份地址仍为 `https://localhost:5243`，购物车服务地址仍为 `http://localhost:5221`。转发将店铺 API 发往本机50861，其他请求发往11632。验收结束保留该本机验收地址，窗口停在B店商品详情，可直接查看效果。

复用已登录账号 `shjinfo`。该账号拥有全局 `ShopAdministrator`、`Registered` 角色，但不是两家验收店的店主或职员，在两店按普通客户流程进入 Catalog、详情及可编辑购物车；本轮没有变更任何账号角色。两家独立验收数据库为 `accept_shop_0000000001`、`accept_shop_0000000002`。该客户原先在两库均无购物车条目，先通过 SQL 准备 A 店商品2件、B店商品5件；此后切店、双击商品、打开本店购物车及加一、减一均通过真实 Windows 界面完成，再独立读取数据库核对，未用模拟购物车响应。

| 场景 | Windows 界面结果 | 独立后台核对 |
| --- | --- | --- |
| A店编辑 | 蓝底白字A、「验收 A 店」；购物车仅有A店商品，2→3；返回 Catalog 再打开详情，角标3；减一恢复2。 | A店2→3→2，B店始终5。 |
| 切到B店编辑 | 橙底白字B、「验收 B 店」；详情角标5，购物车仅有B店商品；加一后重新打开详情角标6，减一恢复5。 | B店5→6→5，A店始终2。 |
| A→B→A回切 | 返回平台搜索店铺后重新进A店，详情恢复蓝底A、A店店名、角标2，没有沿用B店图片、名称或数量。 | 两店恢复A2、B5。 |
| 测试数据清理 | 清理临时条目后重新打开A店购物车，显示本店购物车为空；再次打开A、B详情，两店均无数量角标，图片与店名仍各自正确。 | 两店均恢复测试前空购物车。 |

数量证据为独立数据库查询的商品行快照，不是HTTP抓包：[原始空购物车](evidence/catalog-detail-shop-header/windows-logo/original.json)、[准备A2/B5](evidence/catalog-detail-shop-header/windows-logo/seeded.json)、[A增加后A3/B5](evidence/catalog-detail-shop-header/windows-logo/a-increased.json)、[A恢复后A2/B5](evidence/catalog-detail-shop-header/windows-logo/a-restored.json)、[B增加后A2/B6](evidence/catalog-detail-shop-header/windows-logo/b-increased.json)、[两店恢复A2/B5](evidence/catalog-detail-shop-header/windows-logo/both-restored.json)、[最终清理为空](evidence/catalog-detail-shop-header/windows-logo/cleaned.json)。清理仅删除本轮准备的条目，服务端修订号正常递增；没有提交订单或执行支付。

截图归档时发现早期保存函数引用了旧状态，错误命名的重复画面未纳入文档证据。保留的以下图片是修正保存方式后重新获取、逐一核对的最终画面，均在临时购物车清理后拍摄，因此不用于证明中途的3、6件角标；中途增减与角标结果来自本轮实际界面观察，数量变更另有上述后台快照：

- [A店蓝底A与店名](evidence/catalog-detail-shop-header/windows-logo/a-detail-final-empty.jpg)、[对应UI树](evidence/catalog-detail-shop-header/windows-logo/a-detail-final-empty.txt)
- [B店详情橙底B与店名](evidence/catalog-detail-shop-header/windows-logo/b-detail-final-empty.jpg)、[打开详情前的Catalog UI树](evidence/catalog-detail-shop-header/windows-logo/b-catalog-before-detail.txt)（该次截图与UI树采集不同步，店铺详情外观以截图为准）。
- [A店测试购物车清理后](evidence/catalog-detail-shop-header/windows-logo/a-cart-cleaned.jpg)、[对应UI树](evidence/catalog-detail-shop-header/windows-logo/a-cart-cleaned.txt)

本轮结果：Windows下两店真实logo、店名、本店购物车编辑及返回详情后的数量同步通过，没有发现串店。未重跑既有单测或构建，未将未执行的Windows旧详情作用域失效测试列为本轮通过项。无需因本次文档更新重启当前程序。地图、品牌等未提交工作保留，华为云443继续搁置。

## 旧详情切店、切换账号防护补查（2026-11-20）

本轮在主仓库继续复用上述 Windows 进程42368。实际窗口停在B店详情，橙底B、店名「验收 B 店」、当前客户 `shjinfo` 均正确。`CatalogItemView` 使用 `Shell.PresentationMode="ModalNotAnimated"`：详情打开时，背景的店铺导航与退出账号入口被模态层阻挡。实际点击详情上方灰色背景内的「退出登录」位置后，详情和已登录客户仍保留，没有进入退出或另一账号会话。见[实测画面](evidence/catalog-detail-shop-header/windows-scope/modal-blocks-background.jpg)及[UI树](evidence/catalog-detail-shop-header/windows-scope/modal-blocks-background.txt)。背景控件虽出现在UI树中，并不代表可透过模态层操作。

因此，首次补查未完成 Windows 窗口内“保留旧详情并切店／切换账号后，数量清除、按钮禁用”的端到端验收；未把源代码检查、单测或先关闭详情再切店记作该场景通过。当时未增加临时驱动或修改正式导航来制造界面结果。后续经用户要求增加独立Debug验收入口，完成情况见下方“独立 Windows Debug 验收入口”及跨账号补验结果。

针对该防护增加了 `CatalogShopModeTests.OpenDetailInvalidatesThroughCustomerEventsAndRejectsBothOldActions` 四个数据用例：切店、退出登录、切到另一账号，以及同账号退出后重登。测试连接真实 `CustomerContext`、`ShopContext`、Catalog详情导航生成的闭包和 `CatalogItemViewModel`，服务与导航使用测试替身，logo使用测试ImageSource引用，不代表Windows图片渲染或真实账号登录。保持详情激活后发出实际上下文事件，验证：

- 原店名与原logo引用不变，不采用新店的品牌。
- 原数量3清为0，隐藏角标，`CanEditShopCart=false`，旧客户名清空；新作用域的数量17不能出现在旧详情。
- 执行旧详情购物车命令、保存的购物车回调和加购命令后，没有新增购物车请求或购物车导航，新作用域数量17不变。

四个新用例4/4通过；随后同一主仓库工作区客户端单测517/517通过，0失败、0跳过。见[测试摘要与四个用例](evidence/catalog-detail-shop-header/windows-scope/test-summary.json)、[全量运行日志](evidence/catalog-detail-shop-header/windows-scope/all-tests.txt)。测试项目构建0错误、22个现有编译及分析器警告。早期新夹具缺少用户名，被身份规则判定为游客，已补齐用户名并使身份测试替身随当前上下文返回数据后重跑通过；未改业务代码。运行命令为：

```powershell
dotnet build tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj -p:TargetFramework=net10.0 --artifacts-path artifacts/catalog-merchandising-tests-fixed --no-restore
& artifacts/catalog-merchandising-tests-fixed/bin/ClientApp.UnitTests/debug/ClientApp.UnitTests.exe --report-trx --results-directory artifacts/windows-detail-scope/final-results
```

北京时间10:39的[本机后端只读核查](evidence/catalog-detail-shop-header/windows-scope/backend-readback.json)显示：`shjinfo` 两店均空；独立普通客户 `d090749` 仍为A店2件、B店5件，各店组合条目为0。本轮没有登录第二个真实账号，没有写入测试数据库或修改角色，该快照只证明当时后台状态，不能代替切换账号后的端到端隔离验收。

本轮新增回归测试与文档证据，未重新构建或替换正在运行的Windows应用，无需重启。真机未安装，地图、品牌等既有工作继续保留，华为云443继续搁置。

### 独立 Windows Debug 验收入口

经用户要求，增加显式开启的 `ESHOP_DETAIL_SCOPE_ACCEPTANCE=1` 模式。该入口及详情内的验收操作栏只编译到 Windows Debug，普通启动不显示，Release及Android不包含这套控制代码。内存版 `ISettingsService` 使用独立随机设备标识与内存令牌，不读取或覆盖正常Windows客户端持久化的设置与会话。默认仅连接身份服务 `https://localhost:5243` 和本机验收网关 `http://127.0.0.1:11636`。

入口先由用户在本机界面登录普通验收账号，再进入正式Catalog。详情内可见的Debug按钮通过正式 `IShopContext.SetShopAsync` 切换A/B店，通过正式 `IIdentityService.SignInAsync` 登录另一客户；旧详情对象和页面保持打开。额外的「执行旧购物车命令」仅为验收禁用按钮背后的命令守卫，实际调用原 `ViewShopCartCommand`；旧加购仍点击原详情中的「加入购物车」。没有替换商品、图片、购物车接口或失效检查。

独立构建路径为 `artifacts/catalog-detail-scope-windows/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，本轮启动进程27748，窗口标题「街商汇 · 旧详情作用域验收」。既有进程42368保留。新构建0警告、0错误，完整客户端单测517/517通过，见[Windows构建日志](evidence/catalog-detail-shop-header/windows-scope/debug-windows-build.txt)、[入口改动后的单测日志](evidence/catalog-detail-shop-header/windows-scope/debug-entry-tests.txt)。

两个新建的本机普通客户为 `scope110949a`、`scope110949b`，均通过正常注册接口创建，未给店主或职员角色。独立验收库中准备数量分别为A2/B5、A7/B11，[基线及修订号](evidence/catalog-detail-shop-header/windows-scope/live-baseline.json)已保存。账号口令仅保存在Git忽略的本机文件，并限制当前Windows用户访问；不写入文档、日志或源码。登录界面由用户手动操作。

北京时间12:38确认客户一登录成功，「当前店：无」仅表示尚未选店。入口的进店按钮实际先落到平台Catalog，因此通过正常的店铺搜索选择验收店，未将该按钮记作直接进店通过。12:41–12:45通过可见Debug按钮完成旧详情不关闭的双向切店：

| 旧详情与操作 | 详情品牌及购物车状态 | 后台结果 |
| --- | --- | --- |
| A店详情2件，切到B店 | 蓝底A及「验收 A 店」保留；旧详情数量0、角标消失，原购物车按钮标为disabled；背景B店角标5。 | 客户一A2/B5、客户二A7/B11，修订号均为1。 |
| 执行旧A店购物车命令，再点原详情加购 | 未导航到购物车，详情提示「请先登录，或返回所属店铺的商品列表重新打开详情。」；旧详情仍禁用。 | 四个购物车的商品、数量和修订号均与基线一致。 |
| 从B店新开详情5件，切到A店 | 橙底B及「验收 B 店」保留；旧详情数量0、角标消失，原购物车按钮disabled；背景A店角标2。 | 四个购物车及修订号不变。 |
| 执行旧B店购物车命令，再点原详情加购 | 仍停在原B店详情并提示重新打开，未打开A店购物车。 | 四个购物车及修订号不变。 |

截图及UI树：[A店有效详情2件](evidence/catalog-detail-shop-header/windows-scope/live/a-detail-active-2.jpg)、[切B后旧A店禁用](evidence/catalog-detail-shop-header/windows-scope/live/a-detail-stale-after-shop-b.jpg)、[旧A店加购后](evidence/catalog-detail-shop-header/windows-scope/live/a-stale-old-add-attempted.jpg)、[B店有效详情5件](evidence/catalog-detail-shop-header/windows-scope/live/b-detail-active-5.jpg)、[切A后旧B店禁用](evidence/catalog-detail-shop-header/windows-scope/live/b-detail-stale-after-shop-a.jpg)、[旧B店命令与加购后](evidence/catalog-detail-shop-header/windows-scope/live/b-stale-old-actions-rejected.jpg)。每张图片附同名TXT UI树；[旧A店命令提示](evidence/catalog-detail-shop-header/windows-scope/live/a-stale-cart-command-rejected.txt)仅有UI树。

独立数据库快照：[A→B旧操作后](evidence/catalog-detail-shop-header/windows-scope/live/after-shop-switch-old-actions.json)、[双向切店旧操作后](evidence/catalog-detail-shop-header/windows-scope/live/after-both-shop-directions.json)。[Debug按钮事件日志](evidence/catalog-detail-shop-header/windows-scope/live/events.jsonl)记录切店及旧购物车命令；原详情加购为普通界面按钮，未由Debug事件日志记录，结果以UI操作与后台快照相互核对。没有提交订单、支付或修改角色。

12:45将当前店切回B，使客户一的原B店详情重新显示5件、购物车启用，作为换账号场景的独立起点，见[换账号前截图](evidence/catalog-detail-shop-header/windows-scope/live/b-detail-before-account-switch.jpg)。

### 跨账号及退出账号的 Windows 补验完成

12:47:18用户在原B店详情内手动登录客户二 `scope110949b`，旧详情未关闭。实测旧详情仍为橙底B及「验收 B 店」，原客户名清空，数量从5变为0，角标隐藏、原「本店购物车」按钮disabled；黄色验收栏显示当前客户二及B店。背景Catalog已按客户二显示11件，但旧详情没有采用该数量。点击「执行旧购物车命令」仍停在原详情，随后点击原详情「加入购物车」，没有进入购物车或改动任何一方的商品。见[换账号后旧详情](evidence/catalog-detail-shop-header/windows-scope/live/b-detail-stale-after-account-switch.jpg)、[旧命令提示UI树](evidence/catalog-detail-shop-header/windows-scope/live/account-stale-cart-command-rejected.txt)、[旧命令及加购尝试后的画面](evidence/catalog-detail-shop-header/windows-scope/live/account-stale-old-actions-rejected.jpg)。

12:49的[独立后台快照](evidence/catalog-detail-shop-header/windows-scope/live/after-account-switch-old-actions.json)确认客户一A2/B5、客户二A7/B11，各购物车revision仍为1，商品与基线一致。随后关闭旧详情，从客户二B店列表重新双击商品：新详情正确显示橙底B、B店名、客户二和数量11，购物车正常启用，见[客户二新详情11件](evidence/catalog-detail-shop-header/windows-scope/live/account-two-fresh-b-detail-11.jpg)。因此不是通过禁用所有详情入口得到的假阳性。

再通过黄色Debug区「退出当前客户」调用正式退出服务，保留客户二原B店详情。退出后仍显示橙底B和B店名，客户名清空、数量11→0、购物车disabled。分别执行旧购物车命令和原详情加购，仍停在原详情；12:52清理前的[后台快照](evidence/catalog-detail-shop-header/windows-scope/live/after-signout-old-actions.json)中四个购物车数量及revision均与基线一致。见[退出后的旧详情](evidence/catalog-detail-shop-header/windows-scope/live/b-detail-stale-after-signout.jpg)、[退出后旧操作尝试](evidence/catalog-detail-shop-header/windows-scope/live/signout-stale-old-actions-rejected.jpg)。

本轮结论：Windows通过独立Debug可见操作完成双向切店、切换账号及退出账号补验。旧详情保留所属店铺品牌，清零数量、禁用购物车，旧加购未串店或串账号；重新打开新账号详情仍正常可用。事件日志、截图同名UI树和后台快照配套保存。测试未覆盖同账号重新登录的Windows界面场景，该分支由上述回归单测覆盖。

12:52:33仅清理四个本轮准备的商品条目，两测试客户在A/B两店均恢复为空购物车，revision因清理由1增为2，见[清理后快照](evidence/catalog-detail-shop-header/windows-scope/live/live-cleaned.json)。两账号角色仍仅为Registered，见[角色核对](evidence/catalog-detail-shop-header/windows-scope/live/fixture-roles.txt)；未改alice或任何店主、职员角色。没有提交订单或支付。本机临时口令文件已删除，已检查归档文本不包含生成的密码。

验收进程27748最终停在游客状态的旧B店详情，展示品牌保留、数量0及购物车禁用。独立模式未覆盖正常Windows持久会话，[原进程UI树](evidence/catalog-detail-shop-header/windows-scope/live/normal-window-session-retained.txt)确认进程42368仍登录 `shjinfo`。[运行元数据](evidence/catalog-detail-shop-header/windows-scope/live/metadata.json)记录实际程序路径、启动时间与DLL哈希。源码及文档均位于主仓库，本次提交包含独立Debug入口、四种上下文失效回归测试及本轮验收证据；既有业务防护沿用前次实现。517项单测来自完整工作区，其中包含仍留在工作区的既有促销、地图等用例，独立检出的发现数量以实际运行结果为准。当前验收程序已包含本次Debug入口，无需因提交重启。真机未安装，地图、品牌等既有工作保留，华为云443继续搁置。
