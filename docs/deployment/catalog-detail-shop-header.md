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
