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
    AndroidApplicationId = 'cn.jieshanghui.app.updateacceptance'
    DownloadBase = $testBase
    UpdateManifestBase = $testBase
    OutputDir = 'D:\netmaui\eShop\dist\selfupdate-android-filing-test'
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

## 验收记录（2026-11-18）

原始文件复核：尚保留本机 `artifacts/win-selfupdate-https/verified-apply.log`；其余原始取证文件未归档，见下文已有摘录。

下列记录使用当时的旧 Android 包名。当前包名及版本迁移见 [备案材料](app-filing.md)。

验收使用本机 Windows HTTPS 目录 `https://localhost:18444/`，Android 使用 USB 转发的独立目录 `https://localhost:18443/` 和验收包名 `com.companyname.eshop.updateacceptance`。以下为实测日志、命令输出和界面文字摘录。所有测试包留在本机，生产站点未参与。

### 1. 版本代码一致

以下为 `adb shell dumpsys package com.companyname.eshop.updateacceptance` 的版本字段，以及本地清单的版本字段。

```text
versionCode=102 minSdk=23 targetSdk=36
versionName=1.0.2
Manifest code=102 min=102 shaMatch=True
```

Windows 用同一整数发布 `versionCode=101`，更新后读取 exe 的 FileVersion。

```text
"versionCode": 101,
1.0.1.101
```

### 2. 冷启动节流

Android 101 连续两次强制停止并重新启动之间，Kestrel 日志只出现一次清单请求。

```text
      Request finished HTTP/1.1 GET https://localhost:18443/version-android.json - 200 285 application/json 0.6402ms
Manifest requests during two cold launches=1
```

### 3. 下载进度和取消控件

Windows App 更新页实测截屏文字和同一次下载的服务端字节计数：

```text
更新到 1.0.1
安装包大小 100.6 MB
正在下载 39%
取消下载
Fixture ZIP clientapp-win-1.0.1.zip: 105506135/105506135 bytes sent
```

受控下载测试的进度序列和取消清理结果：

```text
PASS monotonic progress 0,0.25,0.51,0.76,0.99,1
PASS cancel removed package and .part
```

### 4. SHA-256 拒绝

Android 测试中改变 102 APK 的一个字节，大小不变，仍在 101。Windows 测试中改错清单哈希的最后一位，进程保持运行，更新器未启动。

```text
PHONE: 更新包大小或 SHA-256 校验失败
Checksum failure shown=True
Restored SHA256 match=True
versionCode=101 minSdk=23 targetSdk=36
```

```text
更新包大小或 SHA-256 校验失败，请重试。
1.0.1.101
PID 28380 still running=True
update.zip=False
update.zip.part=False
```

正式签名 Android 包的私有缓存目录未直接枚举。受控测试另验证了哈希和大小错误后均无安装包或 `.part`。

```text
PASS hash/size mismatch rejected, no package or .part
PASS hash/size mismatch rejected, no package or .part
```

### 5. Android 系统安装

100 经 App 下载 101 并由用户在系统安装器中确认。以下为安装器 Activity 及更新前后的 `dumpsys package` 摘录。

```text
versionCode=100 minSdk=23 targetSdk=36
versionName=1.0.0
topResumedActivity=ActivityRecord{90821989 u0 com.miui.packageinstaller/com.miui.packageInstaller.NewInstallerPrepareActivity t13962}
versionCode=101 minSdk=23 targetSdk=36
versionName=1.0.1
```

### 6. Android 安装来源权限

首次下载并校验后，验收包显示以下提示。点击安装权限设置后，`dumpsys activity` 确认启动的是该验收包的专属设置页。

```text
请允许街商汇安装未知应用。返回后点「立即更新」，已校验的安装包会直接复用。
打开安装权限设置
Intent { act=android.settings.MANAGE_UNKNOWN_APP_SOURCES dat=package:com.companyname.eshop.updateacceptance xflg=0x4 cmp=com.android.settings/.Settings$ManageExternalSourcesActivity }
```

### 7. Windows 从 App 更新并自动重启

从版本 100 的 App 启动页点击「立即更新」。以下是从安装目录读取的 FileVersion 和 `update\apply.log` 原文。

```text
1.0.0.100
1.0.1.101
2026-11-18T08:58:30.6925299+08:00 已等待旧进程退出（PID 12748）。
2026-11-18T08:58:34.0212752+08:00 已替换 current，旧版本位于 C:\Users\Administrator\AppData\Local\Jieshanghui\ClientApp\backup\20261118-085830-8a2bd24ff5f54a08b87c1d2aff5ce967。
2026-11-18T08:58:37.2858896+08:00 已启动新版 1.0.1.101（PID 19812）。
```

### 8. Windows 坏包回滚

把清单哈希改错时，下载阶段直接拒绝，见第 4 项。为单独验证替换后的回滚，使用大小和哈希均正确的测试 ZIP，其中的 `ClientApp.exe` 文件版本为 `1.0.2.102`，启动后立即退出，退出码为 42。

```text
1.0.1.101
2026-11-18T09:05:02.9625242+08:00 已等待旧进程退出（PID 50588）。
2026-11-18T09:05:03.0642466+08:00 已替换 current，旧版本位于 C:\Users\Administrator\AppData\Local\Jieshanghui\ClientApp\backup\20261118-090502-7c5a09505dbe4793b1bc07efa75fdabd。
2026-11-18T09:05:03.2241778+08:00 更新失败：新版启动后意外退出，代码 42。
2026-11-18T09:05:03.2312053+08:00 已从 backup 恢复旧版本。
2026-11-18T09:05:03.2527844+08:00 已重新启动旧版本。
backup directory exists=True
backup entries=0
```

恢复进程的 PID 为 `49984`。备份目录中的旧版本通过重命名恢复到 `current`，所以目录仍存在，条目为 0。恢复后的 App 截屏文字如下，点击「确定」后回到主界面。

```text
更新失败
已尝试恢复原版本。详情见安装目录下的 update\apply.log。
确定
```

首次实跑发现两个 Windows 问题，分别提交修复。工作目录锁定修复为 `f1e38df`，失败提示崩溃修复为 `2ea5a26`。本节记录的是修复后的复测结果。

### 9. 强制更新

Android 101 收到 `minVersionCode=102`，按返回键后仍停留在更新页。以下为返回后的 `uiautomator` 摘录和安装后版本。

```text
更新到 1.0.2   [48,132][672,202]
安装包大小 38.1 MB   [48,230][672,268]
此版本需要更新后才能继续使用。   [48,296][672,334]
立即更新   [48,362][672,434]
versionCode=102 minSdk=23 targetSdk=36
versionName=1.0.2
```

### 10. 断开更新入口与 HTTP 500

移除 Android USB 测试入口后冷启动，更新页未弹出，主 Activity 仍在前台。Windows 在 HTTP 500 时启动，显示主页面且未弹更新页。

```text
Offline launch:
topResumedActivity=ActivityRecord{170940363 u0 com.companyname.eshop.updateacceptance/crc649b6e63e017902015.MainActivity t13965}
地图   [32,97][113,151]
      Request finished HTTP/1.1 GET https://localhost:18444/version-windows.json - 500 0 - 5.3311ms
```

### 11. Release 全量构建

Windows x64 和 Android 高德 ARM64 均执行 `dotnet build -t:Rebuild -c Release`。以下为各自命令输出尾部。Android 的编译验收使用调试签名，第 12 项的真机安装使用正式签名包。

Windows x64：

```text
    23 个警告
    0 个错误

已用时间 00:01:07.86
```

Android 高德 ARM64：

```text
    235 个警告
    0 个错误

已用时间 00:03:52.10
```


### 12. Android 普通与高德清单各完成一次更新

普通包经系统安装 100，随后 App 内更新到 101，见第 5 项。高德包 103 由系统安装，随后 App 内下载并交系统安装器更新到 104。以下为 `aapt` 检查、HTTPS 下载和真机版本证据。

```text
A: android:name(0x01010003)="com.google.android.geo.API_KEY" (Raw: "com.google.android.geo.API_KEY")
A: android:name(0x01010003)="com.amap.api.v2.apikey" (Raw: "com.amap.api.v2.apikey")
102/103/104 signer match=True
versionCode=103 minSdk=23 targetSdk=36
      Request finished HTTP/1.1 GET https://localhost:18443/clientapp-1.0.4.apk - 200 64031881 application/vnd.android.package-archive 11552.2172ms
versionCode=104 minSdk=23 targetSdk=36
versionName=1.0.4
```

验收包使用独立包名，地图 Key 的正式包绑定未纳入本次验收。

### 仓库卫生

以下三条命令均无输出，`dist/` 命中提交 `fc39515` 的忽略规则。

```powershell
git ls-files -- '*.apk' '*.zip'
git status --porcelain -- dist
git log --all --oneline -- '*.apk'
```

```text
.gitignore:508:/dist/	dist/selfupdate-android-test/version-android.json
```

额外检查 `git ls-files -- '*.keystore' '*.jks'` 的输出发现已有的旧签名库记录。本次未读取、修改或提交该文件。

```text
eshop-release.keystore
```
