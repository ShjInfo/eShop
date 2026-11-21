# 经营后台顶栏收起与恢复

2026-11-21，在主仓库 `D:\netmaui\eShop` 实现。

## 操作

- 经营／平台维护共用顶栏上沿中央增加向上三角。鼠标移入或键盘聚焦时显示，点击后同时隐藏顶栏、TabBar、经营导航侧栏和工具栏，当前操作区铺满应用内容区域；触屏端保留可见入口。
- 顶部中央保留小舌签，仅显示当前店名；没有店名时显示「街商汇」。点击同时恢复原顶栏、TabBar、工具栏和侧栏。
- 使用原有操作视图，不重新创建收银表单。离开 POS 自动恢复导航；Android 返回键在专注状态下优先恢复导航（电子小票浮层仍优先关闭）。
- Windows 系统窗口标题栏及最小化、关闭按钮保留。本功能没有切换为系统独占全屏。

## 初期 Windows 独立预览验收

独立 Debug 入口 `EshopPosFocusPreview=true` 使用和实际 POS 相同的 `PosFocusController`；预览不连接营业服务，不登录，不开班，不支付，不执行期初启用。

| 场景 | 结果 | 证据 |
| --- | --- | --- |
| 录入数量 7，原导航展开 | 通过 | [展开](evidence/pos-focus-layout/01-expanded.jpg) |
| 点击收起 | 顶栏、TabBar、侧栏、工具栏消失，中央舌签显示店名，数量仍为 7 | [收起](evidence/pos-focus-layout/02-collapsed.jpg) |
| 点击中央舌签 | 原导航同时恢复，数量仍为 7 | [恢复](evidence/pos-focus-layout/03-restored.jpg) |
| 收起后打开操作说明 | 其他页面正常显示导航 | [离页](evidence/pos-focus-layout/04-navigation-restored.jpg) |
| 返回 POS | 导航展开、数量仍为 7 | [返回](evidence/pos-focus-layout/05-returned.jpg) |

当时预览窗口停在收起状态。[UIA 文本](evidence/pos-focus-layout/final-accessibility.txt)确认数量为 7、仅保留恢复舌签，没有原导航控件。截图 01—05 记录初版文字按钮入口，最终入口已改为下面的悬停三角。

运行程序路径：`D:\netmaui\eShop\artifacts\windows-pos-focus\bin\ClientApp\debug_net10.0-windows10.0.19041.0_win-x64\ClientApp.exe`。

Windows Debug 构建通过，0 警告、0 错误；客户端单测 596/596 通过。日志见本目录证据中的 `build.txt`、`client-tests.txt`。

此阶段只验收独立 Windows 布局预览；后续真实经营后台验收见下节。真实收银会话、Android 返回键和移动端布局尚未实测。正式开店启用、营业库切换均未执行，华为云 443 继续搁置。

## 顶栏悬停入口与紧凑店名（同日后续）

收起功能已扩展到采用 `AdminNavigationHost` 的经营／平台维护页面，不再限于 POS。入口位于顶栏上沿中央，替代工具栏文字按钮；Windows 和 Mac 鼠标移入显示向上三角，移开隐藏，键盘聚焦时也显示。Android／iOS 保留可见三角，方便触屏操作。点击后仍同时收起顶栏、TabBar、工具栏和侧栏。

恢复舌签店名改为 10 字号、按钮高度 22、最小宽度 96、最大宽度 220，减少占用面积。

Windows 独立布局预览复验通过：

- [未悬停时三角隐藏](evidence/pos-focus-layout/06-triangle-hidden.jpg)
- [移入顶栏中央时三角显示](evidence/pos-focus-layout/07-triangle-hover.jpg)
- [点击舌签后导航恢复](evidence/pos-focus-layout/08-triangle-restored.jpg)
- [紧凑店名舌签](evidence/pos-focus-layout/09-small-tongue.jpg)

紧凑版预览运行路径为 `artifacts/windows-workspace-focus-small/bin/ClientApp/debug_net10.0-windows10.0.19041.0_win-x64/ClientApp.exe`。该阶段 Windows 构建 0 警告、0 错误，日志 `artifacts/windows-workspace-focus-small-build.txt`。上述 596 项单测属于初期验证，后续布局调整通过构建和交互复验；触屏布局仍待实测。

## shjinfo 真实经营后台验收（2026-11-21）

使用 computer-use 技能在主仓库构建的 Windows 业务版、本机后端验收，由用户在界面登录 shjinfo。当前店为「山海经信息」，没有使用布局预览入口或模拟身份。

实测发现 Shell 固定顶栏高度下，新增独立上沿行会裁切原店名和账号按钮。已改为顶栏内中央叠放三角，不增加顶栏高度；修复后店铺首字标志、店名、shjinfo、购物车、私信和「退店」完整显示。

| 场景 | 结果 | 证据 |
| --- | --- | --- |
| 开店向导展开、鼠标未悬停 | 店铺顶栏完整，三角隐藏，TabBar、侧栏显示 | [展开](evidence/shjinfo-header-focus/01-expanded.jpg) |
| 移入顶栏中央 | 出现向上三角和收起提示 | [悬停](evidence/shjinfo-header-focus/02-hover.jpg) |
| 点击三角 | 顶栏、TabBar、工具栏、侧栏同时隐藏；只留「山海经信息」小舌签，向导铺满操作区 | [收起](evidence/shjinfo-header-focus/03-collapsed.jpg) |
| 点击店名舌签 | 原顶栏、四个 Tab、工具栏、侧栏恢复；启用日期、主仓库和步骤展开状态保持 | [恢复](evidence/shjinfo-header-focus/04-restored.jpg) |
| 货币设定页收起／恢复 | 同样通过；人民币、平台默认币种状态保持，未操作币种控件 | [展开](evidence/shjinfo-header-focus/05-currency-expanded.jpg)、[收起](evidence/shjinfo-header-focus/06-currency-collapsed.jpg)、[恢复](evidence/shjinfo-header-focus/07-currency-restored.jpg) |

控件树证据：[收起时仅有操作区和恢复舌签](evidence/shjinfo-header-focus/06-currency-collapsed-uia.txt)；[恢复后含 AdminShopName、AdminCustomerName、四个 Tab 和经营侧栏](evidence/shjinfo-header-focus/07-currency-restored-uia.txt)。Windows 的 TabBar 显示在顶部导航区域，本轮检查的就是该四个 Tab 的同步隐藏／恢复。

实际程序：`D:\netmaui\eShop\artifacts\windows-shjinfo-header-focus-v2\bin\ClientApp\debug_net10.0-windows10.0.19041.0_win-x64\ClientApp.exe`。旧业务窗口和独立预览已关闭，当前业务窗口停在开店向导展开状态，无需再次重启。[构建日志](evidence/shjinfo-header-focus/build.txt)：0 警告、0 错误；本轮只做布局构建与真实交互复验，没有重复运行客户端全量单测。

未编辑或保存开店草稿，未修改币种，未正式启用，未操作营业库切换。地图和品牌改动保留，华为云 443 继续搁置。

## Android 模拟器触屏验收（2026-11-21）

在主仓库构建独立 Debug 包 `cn.jieshanghui.app.emulatordetail` 1.0.17／117，调试签名，安装到 Pixel 7 / API 36 x86_64 模拟器 `emulator-5554`。没有向连接的真机安装。旧快照恢复后 Android shell 无响应，改用保留数据的冷启动恢复正常，没有清空模拟器。

地图提供方：本次 x86_64 模拟器包使用 **Google** 分支；正式 ARM／ARM64 手机包仍使用 **高德（Amap）**。这是项目已有的按 ABI 分支规则，见 `src/ClientApp/ClientApp.csproj` 的 `UseAmapMap` 条件和 `deploy/publish-app.ps1` 的地图选择逻辑，本轮未修改地图配置。截图中的 Google 底图未正常加载；本次只验收经营后台触屏布局，不作为 Google 或高德地图功能验收。

使用正常业务入口和本机后端（身份 `https://10.0.2.2:5243`、网关 `http://10.0.2.2:11632`、购物车 `http://10.0.2.2:5221`），[账号控件树](evidence/shjinfo-header-focus/android/account-context.xml)确认 shjinfo；点击底部「经营」进入「山海经信息」开店向导。

- [展开状态](evidence/shjinfo-header-focus/android/01-expanded.png)：触屏端向上三角常显，无需鼠标悬停；店名、购物车、私信、退店和底部四个 Tab 正常。
- [点击三角收起](evidence/shjinfo-header-focus/android/02-collapsed.png)：顶栏、工具栏、底部 TabBar 同时隐藏，只留中央店名舌签，向导操作区域扩大。
- [点击店名恢复](evidence/shjinfo-header-focus/android/03-restored.png)：店铺顶栏、工具栏、底部「街图／商汇／我的／经营」同时恢复，主仓库、启用日期、步骤展开状态保持。

三态控件树已保存同名 XML。[自动核对结果及 APK SHA256](evidence/shjinfo-header-focus/android/verification.json)确认三角和四个 Tab 的显隐、恢复舌签与主仓库保留。[安装版本](evidence/shjinfo-header-focus/android/installed-package.txt)和[构建日志](evidence/shjinfo-header-focus/android/build.txt)已归档：0 错误、3 条已有 XA4301 原生库重复警告；[AndroidRuntime 核查](evidence/shjinfo-header-focus/android/runtime-errors.txt)未发现致命异常。

本轮没有修改功能源码、没有重跑客户端单测；未编辑或保存草稿、未正式启用。当前模拟器停在开店向导展开状态，真机未安装，地图／品牌改动保留，华为云 443 继续搁置。
