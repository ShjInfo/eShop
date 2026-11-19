# 商品列表双击详情与促销规则

2026-11-19在主仓库 `D:\netmaui\eShop` 完成修改与验证，2026-11-20整理提交。本次提交包含商品卡片双击详情、促销活动完整说明、回归测试和Windows验收证据；地图、品牌、店铺搜索等既有工作保留在工作区，未纳入提交。华为云443继续搁置，本轮没有安装手机包。

## 交互与展示

- 正式 Catalog 取消单击选中即导航，商品卡片双击进入 App 内 `ViewCatalogItem` 详情。单品、组合都保留原来的店铺及商品／组合身份。店主、收银员从其他入口选店自动进入POS的行为不改。
- 卡片“＋”仍走原加购命令，图片右键仍可复制对应网页链接。详情“加入购物车”复用来源列表命令，沿用登录检查、规格选择、组合整组加购、后端计价及当前客户／店铺保护；不把店铺商品写入平台购物车。
- 详情展示完整商品名、说明、当前优惠价、活动中的划线基础价、星级和倒计时。详情打开期间刷新活动起止边界，关闭后停止计时并解除商品、币种事件订阅。
- “促销活动详情”直接展开券、组合、满件阶梯价、限折、直降、免单、预告、尝、奖的完整说明。只展示该商品实际配置的项目；没有活动时明确显示“暂无已配置的促销活动”。
- 满件优惠列出全部数量档位和对应每件单价；组合列出每组总价与各成员数量。限时活动显示减价方式、开始和结束时间，以及进行中／预告／已结束状态。尝、奖展示后台保存的完整规则。
- 说明明确价格计算顺序及服务端结算依据；尝、奖不因此增加延期扣款、自动抽奖或发奖流程。

## 验证

主仓库完整工作区客户端单测[508/508通过，无失败、无跳过](evidence/catalog-product-details/client-tests.log)；新增覆盖全部阶梯档位与尝奖规则、活动预告及到期、组合身份和成员、详情加购委托、停止监听以及单品／组合详情导航。该工作区包含其他未提交的地图等功能及测试，单独检出的用例数以该检出实际发现为准。

Windows Debug最终构建[0警告、0错误](evidence/catalog-product-details/windows-build.log)，程序位于 `artifacts/catalog-details-windows-fixed/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`，验收时进程为9360，见[实际进程](evidence/catalog-product-details/windows-process.json)。

最初UI验收受锁屏影响，用户解锁后继续完成以下Windows实测。期间发现Windows名称文字控件会拦截父级双击事件：图片能打开、名称不能打开。已为Windows卡片改用可接收已处理事件的原生 `DoubleTapped`，排除按钮来源，避免双击“＋”误开详情；Android仍使用MAUI双击识别器。修复后重新构建并通过名称、图片和返回操作验证。

## 解锁后Windows与本机后端实测

| 检查 | 实际结果与证据 |
| --- | --- |
| 单击保留列表 | 正式Catalog的真实商品单击不导航；修复版店铺头盔名称单击后仍显示三张卡片，[店铺单击记录](evidence/catalog-product-details/shop-single-click-list.txt) |
| 名称双击 | 真实平台商品Adventurer GPS Watch名称双击打开同名详情，价格199.99，[名称双击记录](evidence/catalog-product-details/name-double-click-details.txt) |
| 图片双击 | 专用店铺2的头盔图片双击打开头盔详情，价格199.00；未配置活动时显示“暂无已配置的促销活动”，[单品详情](evidence/catalog-product-details/shop-single-details.txt) |
| 组合双击 | 同店组合名称双击打开组合详情，每组299.00，头盔×1、冰爪×2；完整显示每组购买、价格叠加和参与规则，[组合详情](evidence/catalog-product-details/shop-bundle-details.txt) |
| 返回列表 | 单品、组合详情的返回按钮均回到原店铺三张卡片，没有跳到工作台或结算页；返回后顶栏数量仍为18，[组合返回记录](evidence/catalog-product-details/returned-shop-list.txt) |

本轮使用已登录本机账号、网关 `http://localhost:11632` 和店铺2的真实数据，没有修改商品促销配置、加购、下单或支付。测试商品缺少真实图片，显示默认占位，不将商品图外观计作验收通过。限折、直降、免单、预告、全部数量档位、尝奖规则和到期刷新由本轮单测覆盖；本轮真实商品UI仅验收了无活动与组合规则，不宣称完成其余活动的真实时间边界或实际加购验收。此前加购和右键链接记录见[正式Catalog组合验收](formal-catalog-bundles.md)。

```powershell
dotnet test --project tests/ClientApp.UnitTests/ClientApp.UnitTests.csproj -p:TargetFramework=net10.0 --artifacts-path artifacts/catalog-merchandising-tests-fixed --no-restore
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-windows10.0.19041.0 -c Debug -p:RuntimeIdentifier=win-x64 -p:TargetFrameworks=net10.0-windows10.0.19041.0 --artifacts-path artifacts/catalog-details-windows-fixed
```
