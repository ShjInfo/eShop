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

## 遇到问题时

- **无设备或未授权**。检查 USB 调试、数据线、驱动和手机弹窗。ADB 未在 PATH 或默认目录时，用 `-Adb` 指定其完整路径。
- **证书过期**。Android 测试证书有效期 14 天，到期后下次运行自动生成新证书。仍持旧指纹的 Android 验收包无法通过旧渠道取得新包，需手动覆盖安装本次同签名 APK 作为新基线。Windows 重新检查 `dotnet dev-certs https --check --trust`，按需重新信任并重启测试服务。
- **清单 404**。访问该端口的 `/health`，然后检查 `/version-android.json` 或 `/version-windows.json`。首次构建完成前清单可能尚未生成。服务日志位于 `artifacts\selfupdate-<platform>-https`。
- **更新后版本未变**。比较清单的 versionCode 与实际安装版本。Android 检查系统安装器是否确认，Windows 查看 `apply.log` 是否替换或回退。旧的 Release 验收基线若曾检查过，第一次过渡可从设置页点「检查更新」。
- **端口占用**。本工作流会复用经过身份与 TLS 校验的同一服务。其他服务占用端口时，先在终端用 `Get-NetTCPConnection -LocalPort 18443,18444 -State Listen` 查看进程，再关闭原测试服务。
