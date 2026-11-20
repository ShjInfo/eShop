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
