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
