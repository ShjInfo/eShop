# ClientApp 自更新发版

Android 和 Windows 分别读取 `version-android.json` 和 `version-windows.json`。每个平台可独立发布，发版时该平台的版本名和整数版本代码都必须比上一版大。两端都发同一版时，使用同一对值。客户端只比较整数代码。

在 `D:\netmaui\eShop` 执行：

```powershell
.\deploy\publish-app.ps1 -Platform both -Version 1.0.1 -VersionCode 101 -MinVersionCode 100 -Notes '更新说明'
```

`-Version`、`-VersionCode` 分别注入构建属性 `EshopVersionName`、`EshopVersionCode`。`-MinVersionCode` 是允许继续使用的最低整数版本。只有发生协议不兼容时才提高它，并先确认新版安装包和更新入口可达。Windows 的 FileVersion 末段与整数版本代码一致，例如 `1.0.1.101`。

Android 使用现有发布 keystore，构建前从保管处加载 `ESHOP_ANDROID_KEYSTORE`、`ESHOP_ANDROID_STOREPASS`、`ESHOP_ANDROID_KEYALIAS`，如有独立密钥密码再加载 `ESHOP_ANDROID_KEYPASS`。必须用同一把发布密钥签发后续版本。丢失或更换 keystore 后，旧用户的 Android 安装无法通过自更新迁移到新签名。

保留上一版清单于 `dist\download`，或将线上上一版清单复制回该目录，让脚本检查两项版本是否都递增。发布同一平台时也可通过 `-SkipBuild -AndroidApk <签名 APK>` 或 `-SkipBuild -WindowsPublishDir <发布目录>` 复用既有产物。脚本会验证包内版本、生成大小和 SHA-256，安装包地址默认为 `https://jieshanghui.cn/download/`。迁移存储时可用 `-DownloadBase` 指定 HTTPS 目录。先上传带版本的包和下载页，再上传对应平台清单。Android 同时保留 `version.json` 与 `clientapp-latest.apk` 兼容旧下载页。

Windows 首次安装请将 ZIP 的全部内容解压到 `%LOCALAPPDATA%\Jieshanghui\ClientApp\current`，从这里启动 `ClientApp.exe`。Windows 更新日志位于相邻的 `update\apply.log`。更新失败时更新器会尝试恢复旧目录并重启旧进程。

Android 下载并校验后会打开系统安装界面，用户需手动确认。如果系统要求允许此来源安装未知应用，可从更新页打开设置，授权后返回更新。已经校验的安装包会被复用。

启动检查按已装版本节流 24 小时。设置页的「检查更新」可立即重试。已收到并验证过的强制更新要求会保留到安装了符合要求的版本，或收到更新的清单改变要求。
