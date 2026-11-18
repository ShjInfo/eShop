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

## 遇到问题时

- **无设备或未授权**。检查 USB 调试、数据线、驱动和手机弹窗。ADB 未在 PATH 或默认目录时，用 `-Adb` 指定其完整路径。
- **证书过期**。Android 测试证书有效期 14 天，到期后下次运行自动生成新证书。仍持旧指纹的 Android 验收包无法通过旧渠道取得新包，需手动覆盖安装本次同签名 APK 作为新基线。Windows 重新检查 `dotnet dev-certs https --check --trust`，按需重新信任并重启测试服务。
- **清单 404**。访问该端口的 `/health`，然后检查 `/version-android.json` 或 `/version-windows.json`。首次构建完成前清单可能尚未生成。服务日志位于 `artifacts\selfupdate-<platform>-https`。
- **更新后版本未变**。比较清单的 versionCode 与实际安装版本。Android 检查系统安装器是否确认，Windows 查看 `apply.log` 是否替换或回退。旧的 Release 验收基线若曾检查过，第一次过渡可从设置页点「检查更新」。
- **端口占用**。本工作流会复用经过身份与 TLS 校验的同一服务。其他服务占用端口时，先在终端用 `Get-NetTCPConnection -LocalPort 18443,18444 -State Listen` 查看进程，再关闭原测试服务。
