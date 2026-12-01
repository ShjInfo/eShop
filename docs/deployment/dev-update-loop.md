# 开发期自更新

开发机需要 PowerShell 7、.NET 10 SDK 和对应的 MAUI 工作负载。在主仓库根目录运行下列命令。若当前终端的执行策略要求所有脚本签名，使用已安装的 PowerShell 7 启动单次子进程，例如 `pwsh -NoProfile -ExecutionPolicy Bypass -File .\deploy\dev-update.ps1 -Platform android`。

## 首次配置

1. Android 使用之前验收包的正式 keystore 和别名。运行 `.\deploy\dev-secrets.ps1 -Set`，在终端提示处输入口令。`-Show` 只显示路径和别名，`-Clear` 清除本机记录。文件位于 `%LOCALAPPDATA%\Jieshanghui\dev\signing.xml`，口令由 Windows DPAPI 加密，仅当前机器的当前用户能解密。发布时解密到当前进程的临时变量，构建结束即恢复原环境。ARM64 高德包仍使用本机 Amap 构建配置。
2. 用 USB 数据线接手机，打开开发者选项和 USB 调试，接受授权。`adb devices` 应显示且只显示一台状态为 `device` 的设备。Android 的 18443 证书由脚本生成并按指纹绑定验收包，端口通过 `adb reverse` 转发。
3. Windows 运行一次 `dotnet dev-certs https --trust`，确认本机信任提示。开发版从 `%LOCALAPPDATA%\Jieshanghui\ClientAppDev\current` 启动，通过 18444 访问清单，应用替换日志在同级 `update\apply.log`。正式版使用原 `ClientApp` 安装目录。

Android 备案后使用 `cn.jieshanghui.app.updateacceptance`。新验收通道使用 `dist\selfupdate-android-filing-test`，从显式版本创建基线。旧包与旧清单可留作历史证据，旧版安装数据不会迁移。

若本地目录从未发布过，指定首版创建基线：

~~~powershell
.\deploy\dev-update.ps1 -Platform android -Version 1.0.0 -VersionCode 100
.\deploy\dev-update.ps1 -Platform windows -Version 1.0.0 -VersionCode 100
~~~

## 日常发布

~~~powershell
.\deploy\dev-update.ps1 -Platform android -Watch
.\deploy\dev-update.ps1 -Platform windows -Watch
~~~

默认从各自目录的清单读取最新版，增加一位 patch 和一个 versionCode。已有安装时，脚本发布后冷启动验收 App；手机上点击「立即更新」，再在 Android 系统安装器确认。Windows 点击「立即更新」，客户端自动完成替换与重启。若有历史清单但验收 App 未安装，脚本会校验历史安装包并安装它作为基线。`-Watch` 跟随 Android 更新标签或 Windows 替换日志，按 Ctrl+C 结束跟随。

`publish-app.ps1 -Bump` 接受 `major`、`minor`、`patch` 和 `revision`。`revision` 会在本地通道生成四段显示版本，例如 `1.0.4 → 1.0.4.1`。每次发布同时要求显示版本和 versionCode 增大，前者用于展示，后者用于判断新旧与最低支持版本。正式发布显式指定版本。Windows 的文件版本仍由前三段显示版本加 versionCode 组成。

脚本默认在 Android 的 `dist\selfupdate-android-filing-test` 和 Windows 的 `dist\selfupdate-windows-test` 保留最近三版，`-Keep 0` 保留全部。`-MinVersionCode` 可用于测试强制更新。两个后台服务均只监听本机 IPv4 回环。Android 测试证书仅用于指定验收包访问对应 localhost 端口。只有 Debug 的本地更新通道可跳过自动检查的 24 小时节流。

## 回路有多长

旧流程需要七个手工步骤。配置签名和证书后，日常只需运行一条发布命令即可让旧版显示更新提示。应用安装仍需点击「立即更新」，Android 随后由系统安装器确认。

2026-11-18 本机验收中，Android 首次用 DPAPI 配置构建 105 耗时 221.9 秒。真机从 104 安装到 105，两个 APK 的证书 SHA-256 一致。105 连续两次冷启动都读取了清单。之后用一条命令发布 106，发布耗时 157.7 秒，含真机冷启动共 160.2 秒。手机显示「更新到 1.0.6」，输出目录保留 104、105 和 106 三个版本 APK。

Android 105 → 106 真机验收通过。11 月 18 日 10:42:42，手机上的 105 发起检查，约 1 秒后读取到 106 清单。APK 下载返回 HTTP 200，共 94,869,683 字节，与清单一致，耗时 31.4 秒。Android 包管理器记录的实际安装时间为 **2026-11-18 10:47:31（北京时间）**，已安装版本为 **1.0.6（versionCode 106）**，安装器为小米系统安装器（`com.miui.packageinstaller`）。

本地 HTTPS 服务下载日志节选：

~~~text
Request finished HTTP/1.1 GET https://localhost:18443/clientapp-1.0.6.apk - 200 94869683 application/vnd.android.package-archive 31440.1223ms
~~~

Windows 首次发布并启动 100 耗时 49.3 秒。下一条命令发布 101 和冷启动 100 共耗时 27.6 秒，其中发布 25.1 秒。App 下载的 ZIP 返回 HTTP 200，点击更新后日志记录：

~~~text
10:38:38 已等待旧进程退出
10:38:41 已替换 current
10:38:51 已启动新版 1.0.1.101
~~~

同一 Windows 回环服务上的 Release 对照包在两次冷启动中分别发出 1 次和 0 次自动清单请求。MSBuild 在 Debug 中注入调试元数据，Release 即使显式传入同一属性也不注入。

## Windows 当前客户上下文验收

2026-11-18 在主仓库 D:\netmaui\eShop 构建独立 Windows Debug 验收版，使用回环身份服务、商品网关和购物车 gRPC。测试将 Alice 会话的本地到期时间设为过去，确认真实续期成功并轮换刷新凭据。

| 操作 | 商品页购物车数量 | 未读消息 |
| --- | ---: | ---: |
| 登录 Alice | 2 | 1 |
| 退出 | 0 | 0 |
| 登录 Bob | 5 | 0 |
| 退出 | 0 | 0 |
| 再次登录 Alice | 2 | 1 |

旧 Alice 会话尝试写回计数时，在 Bob 会话和新 Alice 会话中均被拒绝。验收后恢复两个购物车，清理测试私信并退出验收账号。原始日志保存在本机的 artifacts/windows-customer-acceptance/run-1.log。

初次启动时地图显示的「登录会话续期后仍未通过验证」来自附近店铺接口。游客拥有购物车和订单的令牌受众，附近店铺接口要求具有店铺访问权限的注册会话。当时的修复在游客状态保留底图并显示「登录后可查看附近店铺。」，登录后继续查询附近店铺。

2026-11-18 本机 Windows Debug 复验通过。游客进入地图显示登录提示且无错误；Alice 登录后，附近店铺查询成功，提示收起（测试位置返回 0 家）；退出后恢复游客提示，清空附近店铺数据。复验日志保存在本机的 artifacts/windows-guest-map-acceptance/run-1.log。

2026-11-19 起，游客可通过公开附近店铺接口浏览店铺。Android 启动时在获得使用期间定位权限后，把手机位置、默认 1000 米范围和首批附近店铺加载到当前客户上下文。地图支持 200、500、1000 和 3000 米四档，切换时同时更新视野和查询半径。位置保留在本次 App 运行的内存中。

2026-11-19 Windows 店铺上下文自动验收通过。在同一 Windows App 进程中，使用本机身份服务，以及独立复制的 accept_catalog_20261119、accept_shop_0000000001 和 accept_shop_0000000002 数据库进行验收。普通客户依次进入 A 店、B 店、A 店，购物车分别显示 A 店商品 2 件、B 店商品 5 件、A 店商品 2 件。商品名、店铺编号、数量和购物车标题均已核对。

店主选 A、B 两店后均自动进入 ShopPosView，页面访问角色为 Owner，后端 POS 会话的 ShopId 与当前店铺一致。测试账号随后仅被授予验收 A 店的 Cashier 角色，选 A 店后自动进入对应 POS，选 B 店仍显示普通商品页。角色和购物车测试数据位于独立验收数据库，窗口在验收结束后退出测试身份。运行日志保存在 artifacts/windows-shop-acceptance/run.log。

本次同时修复 Windows 会话凭据同步访问阻塞界面线程的问题，凭据库读写通过后台任务完成。验收期间桌面截图捕获返回黑屏，以上功能结论依据运行中页面类型、页面模型和后端返回的 POS 会话编号核对。

2026-11-19 Android 模拟器验收通过。使用 API 36 x86_64 模拟器 emulator-5554，安装独立 Debug 1.0.9（versionCode 109、包名 cn.jieshanghui.app.emulatorshop），连接本机身份服务及 Windows 验收使用的两家独立验收店。通过 App 登录服务和正常导航，在运行中的 Android 页面核对购物车、角色和 POS 会话。

| 场景 | 结果 |
| --- | --- |
| 普通客户 A → B → A | 分别仅显示 A 店商品 2 件、B 店商品 5 件、A 店商品 2 件 |
| 店主选 A、B 两店 | 均自动进入对应 POS，Owner 角色、店名和后端 ShopId 一致 |
| 收银员选 A 店 | 自动进入 A 店 POS，Cashier 角色、店名和后端 ShopId 一致 |
| 同一收银员选 B 店 | 保持 B 店普通商品页 |

截图复核发现 Android POS 顶部误标为「采购管理」，已补齐 Android POS 导航项，复验页头显示「门店 POS」。最终运行日志保存在 artifacts/android-shop-acceptance/run.log，购物车截图为 1-customer-1.png、2-customer-2.png、3-customer-1.png，店主截图为 4-owner-1.png、5-owner-2.png，收银员截图为 6-cashier-1.png、7-cashier-other-shop.png。463 项客户端单测全部通过。验收结束后退出测试账号，移除自动验收配置。临时启动校验代码已从主仓库移除。

## 客户、店铺上下文与统一顶栏（2026-11-19）

本次在主仓库 `D:\netmaui\eShop` 整理提交以下行为：

- 当前客户上下文由后端环境、用户身份和会话代次共同隔离，保存客户显示信息、角色、未读数、各店购物车数量、当前店铺、设备位置和附近店铺快照。切换账号时清空身份相关数据，拒绝旧请求迟到写回；登录凭据仍由原身份服务保存。
- 游客启动时也可申请前台定位并浏览公开附近店铺。平台统一提供 200、500、1000、3000 米四档，默认 1000 米；地图视野、查询半径与上下文同步。公开结果不含联系信息。
- 点店铺或商品后更新当前店铺，普通客户购物车按该店隔离；店主和收银员进入对应店铺 POS。只有在该店具备相应角色时自动进入 POS，后端继续独立鉴权。普通切换 MAP/CATALOG 保留选店，显式返回平台时才清除。
- 启动预加载商品第一页、品牌分类、筛选配置及客户页头，未改变筛选条件时复用缓存。地图和 Catalog 共用 `CustomerHeaderView`，展示相同的平台/店铺标志、店名、客户名、购物车、消息和账号入口，绑定同一个 CatalogViewModel 与客户上下文。

本地验收证据已随仓库保存到 [customer-shop-context](evidence/customer-shop-context/README.md)。Windows 与 Android 模拟器均通过 A → B → A 购物车隔离、店主两店自动 POS、收银员仅授权店自动 POS 的检查。POS 验收覆盖页面进入与后端店铺/角色匹配，未执行收款交易。

统一顶栏最终使用模拟器独立 Debug 1.0.11（111）复核。MAP 与 CATALOG 两页的品牌、购物车、消息、注册入口位置一致；截图分别为 [地图](evidence/customer-shop-context/map-header.png) 和 [Catalog](evidence/customer-shop-context/catalog-header.png)。本次截图仅验证顶栏，不作为 Google 底图连通性证据。Google 和高德地图视图均接入共享顶栏。

主仓库 Windows Debug 构建通过（0 警告、0 错误），Android Google x64 构建通过（3 个已存在的重复原生库 XA4301 警告、0 错误），客户端单测 463/463 通过。另从暂存内容导出快照，验证拟提交版本的 Windows 客户端和 PlatformAdmin.API 均可独立构建，避免依赖其他未提交修改。快照检查发现模板选择页缺少 `ProductPictureSource` 转换器资源注册，已纳入主仓库已有的两行修复，防止模板复制测试回退。真机未安装，华为云 443 继续搁置。

## Android 高德原生控件（2026-11-19）

依据高德官方[控件交互文档](https://developer.amap.com/api/android-sdk/guide/interaction-with-map/control-interaction)，高德分支启用 SDK 原生比例尺、定位按钮及定位蓝点。比例尺随地图缩放自动变化；200、500、1000、3000 米继续作为平台附近店铺搜索范围。

正常定位时不再覆盖自定义「定位到当前位置」按钮。定位未就绪时保留「开启定位」入口，用于现有系统权限申请和失败重试。原生定位使用不自动跟随镜头的模式，按钮回到当前位置后由地图停稳事件查询附近店铺。SDK 返回的位置转换为 WGS-84 后写入当前客户上下文，单纯位置更新不会把用户正在浏览的区域拉回。切出地图页或 App 进入后台时停止原生定位；后台定位权限未增加。

Windows WebView 高德地图同时接入官方 `AMap.Scale` 和 `AMap.Geolocation` 插件，正常使用官方定位图标、标记与精度圈；插件加载异常时保留原有宿主定位入口。定位成功经受限地图消息通道回写客户位置并查询附近店铺，失败提示重试，不改为整页加载失败。定位不使用持续监听。

主仓库客户端单测 466/466 通过，新增检查覆盖原生位置写入上下文、保留手动浏览区域、隐藏页面不接受位置、关闭 GPS/使用模拟位置时不接受自动原生位置、显式点击定位仍可获取位置，以及无效坐标拦截。Windows Debug 构建 0 警告、0 错误；已从 `artifacts/amap-native-controls-windows` 打开新版，直接截图确认官方比例尺、定位图标、定位标记及精度圈显示。JS 控件与消息桥接检查也通过（包含插件异常回退）。

高德 AAR 仅含 ARM/ARM64，常规 x64 构建会自动选择 Google；高德功能验收必须核对实际分支与 ABI，不能以 Google 模拟器画面代替。ARM64 高德 Debug 构建通过，存在 SDK 绑定生成器及重复原生库的既有警告。API 36 模拟器支持 ARM 转译，已运行实际高德 ARM64 Debug 1.0.15（115）并显示底图、比例尺及定位标记。复验发现先关闭定位层会隐藏 SDK 定位按钮，已在重新启用定位层后重新设置按钮可见性。模拟器截图确认右上角原生定位按钮可见；拖动后点击可回到定位点，缩放后原生比例尺由 200 米变为 100 米。截图位于 `artifacts/amap-native-controls/map-pan.png`、`map-recenter.png`、`map-zoom.png`。

补充切页检查时，ARM 转译模拟器在 Catalog → MAP 操作中出现 5 秒输入超时（ANR）；选择等待后能看到商品页，但无响应弹窗仍复现。尚未确认该现象的原因，已保留 `artifacts/amap-native-controls/anr.txt`，本次不将完整切页流畅性或真机性能记为通过。真机未安装，华为云 443 继续搁置。

## 商品列表优惠信息（2026-11-19）

Catalog 商品卡片读取实际商品 `Variants.Offer` 与阶梯价规则，展示当前优惠价、划线原价及活动话术（限时折扣、直降、结束时间、阶梯价起购条件）。无活动时显示正常售价和「暂无活动」，尚未开始的活动只显示预告，阶梯价不作为单件无条件优惠价。存在规格加减价时标注「基础优惠价/基础售价」。百分比优惠按结算规则四位小数舍入，固定减价下限为零，保留原始 `Price` 给原业务使用。

店铺商品到列表模型的映射保留优惠配置；账号/店铺切换继续复用现有范围隔离。列表按卡片实际高度测量，活动文案自动换行；一个页面定时器按下一次活动起止边界更新本地显示，离开页面停止，不增加商品接口请求。

主仓库 `D:\netmaui\eShop` 的 Windows Debug 构建及 Android x64 编译均通过（0 警告、0 错误）。473 项客户端单测通过，覆盖百分比/固定减价、免单、活动起止边界、阶梯条件、规格标识、无效规则、JSON 优惠配置传递及切店/返回平台不串优惠。日志位于 `artifacts/catalog-promotions-tests.log`。真机未安装，华为云 443 未处理。

Windows 已从 `artifacts/catalog-promotions-windows-final` 重开。本轮界面自动化没有返回新窗口的可访问性内容，截图捕获曾返回黑屏，因而未把实际卡片排版或有活动商品的视觉效果记为验收通过。

随后按用户提供的[京东商品页](https://item.jd.com/10173599961031.html)调整列表卡片：白底圆角卡、正方形完整主图与双行标题、红色大号价格数字、小号币种符号与币种代码、灰色划线原价、粉色优惠标签、独立的活动时间说明。仅展示已有折扣与阶梯规则，不增加参考页面中的返京豆、会员补贴或销量信息。金额拆分显示仍使用当前币种配置的汇率与小数位，币种切换后同步更新。Windows Debug 构建和 Android x64 编译均为 0 警告、0 错误，474 项客户端单测通过（新增分段金额格式验证）。新版 Windows 位于 `artifacts/catalog-jd-style-windows-final`。

新版窗口激活后已进入 CATALOG 并完成普通商品卡片的视觉复核：主图完整显示、商品名与价格分行、价格符号和数字字号分开，币种代码保留，未出现文字覆盖。当前平台首屏未配置活动，按条件显示「暂无活动」，未添加虚构优惠用于演示；有活动时的标签内容及边界由模型测试覆盖。本次未安装手机包。

## 遇到问题时

- **地图提示「暂时无法加载附近店铺」且公开接口返回 404**。2026-11-19 本机常规 PlatformAdmin.API 仍运行 11 月 18 日旧程序，缺少游客附近店铺接口。已在主仓库重新构建并通过 Aspire 单独停止、重建、启动 `platform-admin-api`，保持常规网关 `http://localhost:11632` 不变。直连平台端口 50858、经网关的 `/platform-admin-api/api/shops/nearby/public` 均恢复 HTTP 200；200/500/1000/3000 米四档及 `/health` 均通过。测试坐标返回合法空列表，不能据此推断真实客户周围没有店铺。本轮 Windows 界面自动化返回 `GetCursorPos` 拒绝访问（0x80070005），因此仅记录接口复验通过，页面效果需在重新打开客户端后确认。排查时先核对实际运行程序的路径和版本，仅构建独立验收目录不会更新常规服务。
- **无设备或未授权**。检查 USB 调试、数据线、驱动和手机弹窗。ADB 未在 PATH 或默认目录时，用 `-Adb` 指定其完整路径。
- **证书过期**。Android 测试证书有效期 14 天，到期后下次运行自动生成新证书。仍持旧指纹的 Android 验收包无法通过旧渠道取得新包，需手动覆盖安装本次同签名 APK 作为新基线。Windows 重新检查 `dotnet dev-certs https --check --trust`，按需重新信任并重启测试服务。
- **清单 404**。访问该端口的 `/health`，然后检查 `/version-android.json` 或 `/version-windows.json`。首次构建完成前清单可能尚未生成。服务日志位于 `artifacts\selfupdate-<platform>-https`。
- **更新后版本未变**。比较清单的 versionCode 与实际安装版本。Android 检查系统安装器是否确认，Windows 查看 `apply.log` 是否替换或回退。旧的 Release 验收基线若曾检查过，第一次过渡可从设置页点「检查更新」。
- **端口占用**。本工作流会复用经过身份与 TLS 校验的同一服务。其他服务占用端口时，先在终端用 `Get-NetTCPConnection -LocalPort 18443,18444 -State Listen` 查看进程，再关闭原测试服务。
