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

### Android 真机验收

在本机 PowerShell 会话里配置现有 keystore 文件路径和别名。使用隐藏输入读取口令，再在同一个窗口运行发布脚本。构建结束后移除会话里的口令变量。

```powershell
$env:ESHOP_ANDROID_KEYSTORE = 'D:\netmaui\secrets\eshop-release.keystore'
$env:ESHOP_ANDROID_KEYALIAS = 'jieshanghui'
$env:ESHOP_ANDROID_STOREPASS = [Net.NetworkCredential]::new('', (Read-Host 'Keystore 口令' -AsSecureString)).Password
# 只有密钥口令与 keystore 口令不同时，才需要设置 ESHOP_ANDROID_KEYPASS。
```

可使用手机能够访问的独立测试 HTTPS 目录。先将 `$testBase` 设置为该目录的绝对 HTTPS 地址，保留末尾的斜杠，并确认证书受 Android 信任。下例使用独立包名，手机可同时保留主 App 的数据。两个验收包复用正式签名和同一个验收包名。地图 Key 若只登记了主包名，验收包的地图可用性会受影响。

```powershell
$common = @{
    Platform = 'android'
    AndroidApplicationId = 'com.companyname.eshop.updateacceptance'
    DownloadBase = $testBase
    UpdateManifestBase = $testBase
    OutputDir = 'D:\netmaui\eShop\dist\selfupdate-android-test'
}
try {
    .\deploy\publish-app.ps1 @common -Version 1.0.0 -VersionCode 100 -MinVersionCode 100
    .\deploy\publish-app.ps1 @common -Version 1.0.1 -VersionCode 101 -MinVersionCode 100
} finally {
    Remove-Item Env:ESHOP_ANDROID_STOREPASS, Env:ESHOP_ANDROID_KEYPASS -ErrorAction SilentlyContinue
}
```

没有独立测试站点时，在 USB 调试已连接的情况下，另开 PowerShell 7 执行：

```powershell
.\deploy\android-update-acceptance.ps1
```

脚本通过 ADB 转发提供 `https://localhost:18443/`，并输出专用证书 SHA-256 指纹。保持服务窗口运行。在签名窗口中将 `$testBase` 设为该地址，并在执行上面的两条发布命令前给参数表加上 `$common.AndroidTestCertificateSha256 = '<脚本输出的指纹>'`。验收包只对该端口校验这一张专用证书，设备的证书设置和正式包不受影响。本地服务直接读取 `dist\selfupdate-android-test`，无需上传。

在手机上手动安装 100，再把 101 的 APK 和 `version-android.json` 上传至测试目录。打开验收包的「设置 → 检查更新」，由系统安装界面确认。验收构建通过 `UpdateManifestBase` 指定清单目录，`DownloadBase` 指定清单中的包地址。正式发版省略 `UpdateManifestBase`，使用默认的生产清单地址。

Android 下载并校验后会打开系统安装界面，用户需手动确认。如果系统要求允许此来源安装未知应用，可从更新页打开设置，授权后返回更新。已经校验的安装包会被复用。

启动检查按已装版本节流 24 小时。设置页的「检查更新」可立即重试。已收到并验证过的强制更新要求会保留到安装了符合要求的版本，或收到更新的清单改变要求。
