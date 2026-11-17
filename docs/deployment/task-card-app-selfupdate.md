# 任务卡：ClientApp 自我更新（Android + Windows）

> 交给编程工具执行。本卡自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　基线分支：`fix/clientapp-release-build`
> 前置：下载页与 `deploy/publish-app.ps1` 已入库（`332f967`）；签名 keystore **已按方案 B 重建完成**

---

## 1. 现状与前提

| 项 | 现状 |
|---|---|
| 分发方式 | 不走应用商店：APK/安装包直发，`https://jieshanghui.cn/download/` |
| Android 产物 | `clientapp-<ver>.apk`，签名用 keystore（`ESHOP_ANDROID_*` 环境变量） |
| Windows 产物 | **未打包**：`ClientApp.csproj:91` 是 `<WindowsPackageType>None</WindowsPackageType>`，产物是 exe + 依赖目录 |
| 版本号源头 | `ApplicationDisplayVersion=1.0`、`ApplicationVersion=1`（仅 Android 用） |
| 签名 | 已重建（方案 B）。**自更新上线后，keystore 丢失/更换 = 所有已装 Android 用户永久无法更新** |
| 清单文件 | Android 有**两份**（普通 + `AndroidManifest.Amap.xml`），漏改一份高德包就崩 |

**Windows 端的关键限制**：因为不打包成 MSIX，**没有包标识**，用不了 `.appinstaller` 自动更新，
必须自己实现「退出 → 替换文件 → 重启」。这是本卡 Windows 部分的主线。

---

## 2. 设计决策（已定，不要另起方案）

| 决策点 | 选择 | 理由 |
|---|---|---|
| 平台 | Android + Windows 都做；iOS 不做 | iOS 系统禁止自更新 |
| 版本号 | **统一由构建属性 `EshopVersionCode`（整数）注入**，两端共用 | 避免一端用 versionName、一端用 AssemblyVersion，比较口径不一 |
| 比较依据 | 整数 `versionCode` | `"1.0.10" < "1.0.9"` 是经典事故 |
| 更新清单 | **两个文件**：`version-android.json`、`version-windows.json` | 两端发版节奏不同，互不阻塞；一个坏了不影响另一个 |
| 清单地址 | `https://jieshanghui.cn/download/version-*.json` | 与下载页同源 |
| 包地址 | 清单里给**绝对 URL** | 以后迁 OBS/CDN 只改 JSON |
| 检查时机 | 启动检查（节流 24h）+ 设置页手动「检查更新」 | 兼顾触达与打扰 |
| 下载 | 应用内 `HttpClient` + 进度 + **SHA-256 校验** | 弱网/劫持下防止装到半个包 |
| Android 安装 | FileProvider + 系统安装界面，**用户点确认** | 不做静默安装（需 root/设备管理员，违规且危险） |
| Windows 安装 | **更新器脚本**：App 退出后替换文件再重启 | 不打包就没有 MSIX 自动更新；且运行中的 exe 无法覆盖 |
| Windows 免管理员 | 约定安装到 `%LOCALAPPDATA%\Jieshanghui\ClientApp` | 写 Program Files 要 UAC，更新体验会很差 |
| 强制更新 | 清单里 `minVersionCode`，低于它只给「立即更新」 | 协议/接口不兼容时兜底 |

---

## 3. 目标

1. **两端都能自查 → 下载 → 校验 → 安装 → 重启后版本号变化**，全链路可用。
2. 版本号只有一个来源（`EshopVersionCode`），两份清单 + 客户端比较口径一致。
3. 强制更新（低于 `minVersionCode`）能挡住旧版继续使用。
4. 失联、断网、校验失败、安装失败都有明确降级：不崩、不重复下载、不留半成品。

---

## 4. 约束与禁区

- **不做静默安装**、不做绕过系统安装确认的手段。
- **不用 HTTP**；不关闭 Android 的 cleartext 限制。
- 更新逻辑只允许一个服务 + 一个弹窗，不散落在业务页面。
- 两份 AndroidManifest 都要改；`-t:Rebuild` 下 Release 必须 0 错误。
- 一个任务一个 commit，提交信息中文，附实际输出。

---

## 5. 任务清单

### T1　版本号统一注入

- `ClientApp.csproj` 增加构建属性（可被 `-p:` 覆盖）：
  ```xml
  <EshopVersionCode Condition="'$(EshopVersionCode)' == ''">100</EshopVersionCode>
  <EshopVersionName Condition="'$(EshopVersionName)' == ''">1.0.0</EshopVersionName>
  ```
- 通过 `AssemblyMetadata` 注入（**沿用 `LocalBackendEndpoints` 已有的读取写法**）：
  `EshopVersionCode`、`EshopVersionName`；
- Android 侧把 `ApplicationVersion=$(EshopVersionCode)`、`ApplicationDisplayVersion=$(EshopVersionName)` 对齐；
- 运行时可读：`AppInfo.Current.VersionString`（展示） + `AssemblyMetadata` 的 `EshopVersionCode`（比较）。

### T2　清单契约（两个文件）

`version-android.json`：

```json
{
  "version": "1.0.3",
  "versionCode": 103,
  "minVersionCode": 100,
  "apkUrl": "https://jieshanghui.cn/download/clientapp-1.0.3.apk",
  "size": 54525952,
  "sha256": "…",
  "publishedAt": "2026-11-18",
  "notes": "修复扫码偶发失败；商品列表分页优化"
}
```

`version-windows.json`：

```json
{
  "version": "1.0.3",
  "versionCode": 103,
  "minVersionCode": 100,
  "zipUrl": "https://jieshanghui.cn/download/clientapp-win-1.0.3.zip",
  "size": 88080384,
  "sha256": "…",
  "publishedAt": "2026-11-18",
  "notes": "…"
}
```

`deploy/publish-app.ps1` 扩展：`-Platform android|windows|both`，分别产出 APK / Windows zip 与两份清单；
**防呆**：`version` 与 `versionCode` 必须同时递增，脚本拒绝「name 变了 code 没变」。

### T3　更新检查服务（跨平台共用）

`Services/Updates/AppUpdateService.cs`：

- `CheckAsync()` → `NoUpdate` / `OptionalUpdate` / `ForcedUpdate`；
- 平台不同只换清单文件名，其余逻辑共用；
- 超时 10s，失败静默；`Preferences` 存 `lastCheckUtc` 做 24h 节流（手动检查不受限）；
- 服务器 `versionCode <= 本机` 时不提示。

### T4　下载与校验（共用）

- 下到 `FileSystem.CacheDirectory`，先写 `.part` 再改名；进度回调 + 可取消；
- 完成校验 `size` 与 `sha256`，不符则删除并提示重试；
- 失败/取消清理残留，24h 内不自动重试（避免死循环打服务器）。

### T5　Android 安装

- 两份 `AndroidManifest` 加 `<uses-permission android:name="android.permission.REQUEST_INSTALL_PACKAGES" />`；
- 注册 FileProvider（`${applicationId}.fileprovider`，`exported="false"`、`grantUriPermissions="true"`），
  `filepaths.xml` 只暴露 `cache-path` 下的 `update.apk`；
- `Intent.ActionView` + `FileProvider.GetUriForFile` + `SetDataAndType(..., "application/vnd.android.package-archive")`
  + `GrantReadUriPermission | NewTask`；
- Android 8+ 需为该来源授予「安装未知应用」；未授权时给明确文案 + 跳
  `Settings.ActionManageUnknownAppSources`。

### T6　Windows 更新器

目录约定（免管理员）：

```
%LOCALAPPDATA%\Jieshanghui\ClientApp\
  current\            ← 运行中的程序
  update\             ← 下载的 zip、updater 脚本、日志
  backup\<时间戳>\    ← 旧版本，回滚用
```

流程：

1. App 下载 `clientapp-win-<ver>.zip` 到 `update\`，校验 SHA-256；
2. 把更新器脚本复制到 `%TEMP%`（**不要从 `current\` 读**，它马上要被覆盖）；
3. `Process.Start("powershell", "-NoProfile -ExecutionPolicy Bypass -File <temp>\apply.ps1 -Pid <本进程> -Zip <zip> -Root <安装根>")`；
4. App 立即退出；
5. `apply.ps1`：`Wait-Process` 等 PID 结束 → 备份 `current` → 解压覆盖 → 启动 `current\ClientApp.exe`
   → 成功则删备份，失败则从备份还原并把日志写 `update\apply.log`。

要点：

- 脚本里所有路径加引号（可能含空格/中文）；
- 解压用 `Expand-Archive`（PS 5.1 对长路径偶尔失败，必要时用 `tar -xf` 兜底，Windows 10+ 自带）；
- 启动新进程后脚本自行退出，不驻留；
- 若安装根不在 `%LOCALAPPDATA%`（比如装在 Program Files），更新时必须提权，卡里要求**先检测并给提示**，
  不要静默失败。

### T7　界面

- 启动检查完有待更新时弹窗：版本号、`notes`、大小、`立即更新` / `稍后`；
- 强制更新：只给「立即更新」，不可关闭；
- 下载中显示进度（百分比 + 可取消）；
- `SettingsView` 增加一行「检查更新」，显示当前版本号。

### T8　端到端验收

**Android**（真机）：

1. 装 `versionCode=100` → 服务端发 `101` → 冷启弹窗 → 下载 → 安装 → 重启后版本 1.0.1；
2. `minVersionCode=102` 时用 1.0.1 启动 → 不可取消的强制更新；
3. 断网启动 → 不弹窗不报错；
4. `sha256` 改错一位 → 提示校验失败且缓存文件被删。

**Windows**（本机）：

1. 装 `versionCode=100` 的 zip 版本 → 服务端发 `101` → 启动弹窗 → 更新 → 自动重启后是 1.0.1；
2. 更新过程中任务管理器确认旧进程已退出，`current\` 被替换，`backup\` 有旧目录；
3. 故意把 zip 损坏 → 更新失败、备份还原、App 仍能启动（日志在 `update\apply.log`）。

**验收命令**：

```powershell
adb shell dumpsys package com.companyname.eshop | findstr versionCode      # Android
(Get-Item "$env:LOCALAPPDATA\Jieshanghui\ClientApp\current\ClientApp.exe").VersionInfo.FileVersion  # Windows
```

---

## 6. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | 版本号来源 | 两端都来自 `EshopVersionCode`，清单与包内一致 |
| 2 | 24h 节流 | 一天内重复冷启只请求一次 |
| 3 | 下载进度 | 单调递增、可取消、取消后无残留 |
| 4 | 校验 | sha256/size 不符时拒绝安装并清理 |
| 5 | Android 安装 | 调起系统安装界面，装完版本变化 |
| 6 | Android 未授权 | 明确文案 + 可跳设置 |
| 7 | Windows 更新 | 退出→替换→自动重启，版本变化 |
| 8 | Windows 失败回滚 | 坏包时从 backup 还原，App 仍可用 |
| 9 | 强制更新 | 两端都不可跳过 |
| 10 | 断网/5xx | 不崩不弹窗 |
| 11 | Release 构建 | `-t:Rebuild` 0 错误 |
| 12 | 两份 manifest | 普通包与 Amap 包都能更新 |

---

## 7. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| Android `INSTALL_FAILED_UPDATE_INCOMPATIBLE` | 新包签名与已装包不一致 | 必须同一把 keystore；换钥匙只能卸载重装 |
| `FileUriExposedException` | 传了 `file://` | 走 FileProvider 的 `content://` |
| Android 安装界面弹不出 | 缺 `REQUEST_INSTALL_PACKAGES` 或该来源未授权 | 两份 manifest 都加 + 引导设置 |
| Amap 包更新后闪退 | 只改了一份 manifest | 两份同步 |
| Windows 覆盖 exe 失败（拒绝访问） | 进程还在运行 | 必须先退出，由脚本 `Wait-Process` 后再替换 |
| Windows 更新后启动的是旧版 | 解压到了旧目录 / 没覆盖成功 | 覆盖前先清空目标目录，失败从 backup 还原 |
| Windows 更新脚本被杀软拦 | 脚本替换自身可执行文件 | 脚本放 `%TEMP%` 执行；必要时给用户说明加白 |
| Windows 更新要求管理员 | 安装根在 Program Files | 约定装到 `%LOCALAPPDATA%`；检测到非用户目录时提前提示 |
| 每次启动都提示 | 节流没生效 / 下载失败立即重试 | 24h 节流 + 失败退避 |
| iOS 上功能不可用 | 系统不允许 | 该入口在 iOS 上隐藏，文案指向 App Store |

---

## 8. 涉及文件

```
src/ClientApp/ClientApp.csproj                              # T1 版本注入
src/ClientApp/Services/Updates/AppUpdateService.cs          # T3 检查
src/ClientApp/Services/Updates/UpdateDownloader.cs           # T4 下载校验
src/ClientApp/Services/Updates/IUpdateInstaller.cs           # T5/T6 平台抽象
src/ClientApp/Platforms/Android/AndroidUpdateInstaller.cs    # T5
src/ClientApp/Platforms/Windows/WindowsUpdateInstaller.cs    # T6
src/ClientApp/Platforms/Android/AndroidManifest.xml          # T5 权限 + provider
src/ClientApp/Platforms/Android/AndroidManifest.Amap.xml     # T5 同上
src/ClientApp/Platforms/Android/Resources/xml/filepaths.xml  # T5
src/ClientApp/Views/SettingsView.xaml(.cs)                   # T7
src/ClientApp/MauiProgram.cs                                 # 服务注册
deploy/publish-app.ps1                                       # T2 两平台产物 + 两份清单
deploy/windows-updater/apply.ps1                             # T6 更新器脚本（入仓库）
map-mall/download/index.html                                 # 展示版本与 notes
```

---

## 9. 交付

1. 按 T1–T8 分 commit；真机/本机操作记进 PR 描述。
2. PR 描述附第 6 节 12 条的实际结果（含 `dumpsys` 与 `FileVersion` 输出）。
3. 单独写「发版流程」：改哪几个数（`EshopVersionName`、`EshopVersionCode`、`minVersionCode`）、
   两端为何必须同步递增、清单如何生成。
4. 写明「钥匙与自更新的关系」：keystore 丢失 = Android 自更新永久失效。

---

## 10. 不要做

- 不做静默安装 / 后台替用户点确认。
- 不改 HTTP、不关 cleartext 限制。
- 不要用 `version` 字符串比大小。
- 不要只改一份 AndroidManifest。
- 不要在 Windows 上直接覆盖运行中的 exe（必须退出后由脚本替换）。
- 不要跳过 SHA-256 校验。
