# 任务卡：ClientApp 自我更新（Android）

> 交给编程工具执行。本卡自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　基线分支：`fix/clientapp-release-build`
> 前置：App 下载页与 `deploy/publish-app.ps1` 已入库（提交 `332f967`）

---

## 1. 现状与前提

| 项 | 现状 |
|---|---|
| 分发方式 | 不走应用商店，APK 直发：`https://jieshanghui.cn/download/` |
| 版本清单 | `version.json`（`version` / `file` / `latest` / `size` / `sha256` / `publishedAt`），由 `publish-app.ps1` 生成 |
| 版本号源头 | `src/ClientApp/ClientApp.csproj` 的 `ApplicationDisplayVersion=1.0`、`ApplicationVersion=1` |
| 签名 | 正按方案 B 重建 keystore（见 `task-card-app-download.md` T0） |
| 平台 | Android 直发为主；iOS 只能走 App Store；Windows 端（`net10.0-windows`）另有机制 |
| 清单文件 | **两份**：`Platforms/Android/AndroidManifest.xml` 与 `AndroidManifest.Amap.xml`（`UseAmapMap=true` 时用后者） |

**关键耦合**：自更新一旦上线，**keystore 丢失或更换 = 所有已安装用户永久无法更新**（Android 拒绝签名不一致的覆盖安装），只能卸载重装。这条约束从此是硬性的。

---

## 2. 设计决策（已定，按此实现，不要另起方案）

| 决策点 | 选择 | 理由 |
|---|---|---|
| 平台范围 | **只做 Android** | iOS 系统禁止自更新；Windows 端是另一套（MSIX/App Installer），不在本期 |
| 检查时机 | 启动时检查（**节流 24h**）+ 设置页手动「检查更新」 | 启动检查保证大部分人能拿到；节流避免每次冷启都打服务器 |
| 版本比较 | 用 **整数 `versionCode`**，不用 `versionName` 字符串 | `"1.0.10" < "1.0.9"` 的字符串比较是经典事故 |
| 清单地址 | 固定 `https://jieshanghui.cn/download/version.json` | 与下载页同一份，避免两个真相源 |
| APK 地址 | `version.json` 里给**绝对 URL**（`apkUrl`），客户端不拼域名 | 以后迁 OBS/CDN 只改 JSON，不改客户端 |
| 下载方式 | 应用内 `HttpClient` 下到 `FileSystem.CacheDirectory`，带进度 | 不用 DownloadManager：省一路权限与状态同步 |
| 完整性 | 下载后校验 **SHA-256**，不匹配即删除并报错 | 弱网/劫持下防止装到半个包 |
| 安装方式 | `FileProvider` + `ACTION_VIEW`(`application/vnd.android.package-archive`)，**由用户点确认** | 系统要求；**不做静默安装**（需 root/设备管理员，违规且危险） |
| 强制更新 | `version.json` 增 `minVersionCode`，低于它只给「立即更新」 | 用于协议变更、接口不兼容等场景 |
| 提示策略 | 普通更新可「稍后」，强制更新不可关 | — |

---

## 3. 目标

1. App 能自查版本，比当前新时提示更新，**下载 → 校验 → 调起系统安装 → 安装完成版本号变化**全链路可用。
2. `version.json` 契约扩展后，**下载页与 App 共用同一份**，不再各写一套。
3. 强制更新（低于 `minVersionCode`）能挡住旧版继续使用。
4. 全流程 HTTPS，且对失联、断网、校验失败有明确降级（不崩、不重复下载、不骚扰）。

---

## 4. 约束与禁区

- **不做静默安装**、不做「绕过系统安装确认」的任何手段。
- **不用 HTTP**，不关闭 Android 的 cleartext 限制。
- 不把 APK 或 `version.json` 的更新逻辑写进业务页面；单独一个服务 + 一个弹窗。
- 改动不得影响登录、购物车、地图等既有链路；`CliApp` 的 Release 构建必须保持 0 错误（含 `-t:Rebuild`）。
- 两份 AndroidManifest **都要改**（普通版与 Amap 版），漏一份会在 `-p:UseAmapMap=true` 的包上崩。
- 一个任务一个 commit，提交信息中文，附实际输出。

---

## 5. 任务清单

### T1　扩展版本契约（服务端 + 脚本）

`version.json` 新增字段（保持向后兼容，旧字段不删）：

```json
{
  "version": "1.0.3",
  "versionCode": 103,
  "minVersionCode": 100,
  "apkUrl": "https://jieshanghui.cn/download/clientapp-1.0.3.apk",
  "file": "clientapp-1.0.3.apk",
  "latest": "clientapp-latest.apk",
  "size": 54525952,
  "sha256": "…",
  "publishedAt": "2026-11-18",
  "notes": "修复扫码偶发失败；商品列表分页优化"
}
```

- `deploy/publish-app.ps1`：把 `-VersionCode` 透传给 `-p:ApplicationVersion`，并写入上述字段；
  **防呆**：版本号与 `versionCode` 必须同时递增，脚本要拒绝「version 变了但 versionCode 没变」；
- 下载页读 `notes` 展示更新说明（可选，不阻塞）。

### T2　读取本机版本

- `AppInfo.Current.VersionString`（= `ApplicationDisplayVersion`）、`AppInfo.Current.BuildString`（= `versionCode`）；
- 解析失败时按 0 处理并记录日志，不要让整个检查流程抛异常。

### T3　更新检查服务

- 新增 `Services/Updates/AppUpdateService.cs`：`CheckAsync()` 返回「有新版本 / 无 / 强制」三态；
- 超时 10s，失败静默（不弹窗），下次启动再试；
- 本地节流：`Preferences` 存 `lastCheckUtc`，24 小时内不重复请求（手动检查不受限）；
- 服务器返回的 `versionCode` 小于等于本机则不提示。

### T4　下载与校验

- 下到 `Path.Combine(FileSystem.CacheDirectory, "update.apk")`，先写 `.part` 再改名；
- 进度回调（字节/总数），支持取消；取消或失败时删除残留文件；
- 下载完算 SHA-256 与 `sha256` 比对，不一致 → 删除 + 提示"安装包校验失败，请稍后重试"；
- 文件大小与 `size` 不符也按失败处理。

### T5　调起安装

- `AndroidManifest`（**两份**）加：
  ```xml
  <uses-permission android:name="android.permission.REQUEST_INSTALL_PACKAGES" />
  ```
- 注册 FileProvider（`${applicationId}.fileprovider`，`android:exported="false"`、`grantUriPermissions="true"`），
  路径配置只暴露 `cache-path` 下的 `update.apk`；
- 用 `Intent.ActionView` + `FileProvider.GetUriForFile` + `SetDataAndType(..., "application/vnd.android.package-archive")`
  + `AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask)`；
- Android 8.0+ 需用户为该来源应用授予「安装未知应用」；**未授权时给明确文案 + 跳转设置页**（`Settings.ActionManageUnknownAppSources`）；
- 安装成功后 App 会被结束，不需要在进程内做后续处理；下次启动自然就是新版本。

### T6　界面

- 启动时（检查完、且有待更新）弹一个轻量对话框：版本号、更新说明、大小、`立即更新` / `稍后`；
- 强制更新（本机 `versionCode < minVersionCode`）：只给 `立即更新`，关闭按钮无效；
- 下载过程显示进度（对话框内进度条 + 百分比），可取消；
- `SettingsView` 增加一行「检查更新」，显示当前版本号，点击即查（含"已是最新版本"提示）。

### T7　端到端验收（真机）

1. 装 `versionCode=100`（version 1.0.0）的包；
2. 服务端发布 `versionCode=101`（1.0.1），`minVersionCode=100`；
3. 冷启 App → 弹更新提示 → 下载 → 安装 → 重启后 `AppInfo.Current.VersionString == 1.0.1`；
4. 再把 `minVersionCode` 调到 `102`，用 1.0.1 的包启动 → 出现不可取消的强制更新；
5. 断网启动 → 不弹窗、不报错；
6. 手动把 `sha256` 改错一位 → 下载完提示校验失败，且 `cache/update.apk` 被删除。

**验收命令（在开发机上）**：

```powershell
adb shell dumpsys package com.companyname.eshop | findstr versionCode
```

---

## 6. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | 启动检查 | 有新版本时弹窗，无新版本时静默 |
| 2 | 24h 节流 | 一天内重复冷启只请求一次（看服务端日志） |
| 3 | 下载进度 | 百分比单调递增，可取消，取消后无残留 |
| 4 | SHA-256 校验 | 正确时进入安装；错误时提示并删除文件 |
| 5 | 安装 | 调起系统安装界面，装完版本号变化 |
| 6 | 未授权安装 | 给明确文案并可跳转设置 |
| 7 | 强制更新 | 本机 versionCode 低于 `minVersionCode` 时不可跳过 |
| 8 | 断网 / 5xx | 不崩、不弹窗、不影响其它功能 |
| 9 | Release 构建 | `-t:Rebuild` 0 错误 |
| 10 | 两份 manifest | 普通包与 `UseAmapMap=true` 包都能安装更新 |

---

## 7. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| `INSTALL_FAILED_UPDATE_INCOMPATIBLE` | 新包签名与已装包不一致 | **keystore 必须与上次发布同一把**；换了钥匙只能卸载重装 |
| `FileUriExposedException` | 直接传 `file://` | 必须走 FileProvider 的 content:// |
| 安装界面弹不出来 | 未声明 `REQUEST_INSTALL_PACKAGES`，或该来源未授权 | 两份 manifest 都加；未授权时引导跳设置 |
| 点更新没反应、日志说包损坏 | 下载被截断 / 校验被跳过 | 严格比对 size 与 sha256 |
| 提示"已是最新"但服务端更新了 | 字符串比较 `version` 导致 | 一律用整数 `versionCode` |
| Amap 变体安装后闪退 | 只改了普通 manifest，漏了 `AndroidManifest.Amap.xml` | 两份同步改 |
| 每次启动都下载 | 没做节流，或下载失败后立刻重试 | 24h 节流 + 失败退避 |
| 更新包 52MB 下载很慢 | 3M 上行 ≈ 375KB/s，单人约 2.5 分钟 | 尽快把 APK 迁 OBS/CDN（见第 9 节） |

---

## 8. 涉及文件

```
src/ClientApp/Services/Updates/AppUpdateService.cs        # 新增
src/ClientApp/Platforms/Android/AppUpdateInstaller.cs     # 新增（Intent + FileProvider）
src/ClientApp/Platforms/Android/AndroidManifest.xml       # 权限 + provider
src/ClientApp/Platforms/Android/AndroidManifest.Amap.xml  # 同上，两份都要
src/ClientApp/Platforms/Android/Resources/xml/filepaths.xml  # 新增
src/ClientApp/Views/SettingsView.xaml(.cs)                # 「检查更新」入口
src/ClientApp/MauiProgram.cs                              # 注册服务
deploy/publish-app.ps1                                    # versionCode / apkUrl / notes / minVersionCode
map-mall/download/index.html                              # 展示 notes（可选）
```

---

## 9. 交付

1. 按 T1–T7 分 commit；T7 的真机操作记进 PR 描述。
2. PR 描述附第 6 节 10 条的**实际结果**（含 `adb shell dumpsys package` 的版本号输出）。
3. 单独写一节「发布流程」：以后每次发版要改哪几个数（`ApplicationDisplayVersion`、`ApplicationVersion`、
   `minVersionCode`），以及为什么要同时递增。
4. 明确写出「钥匙与自更新的关系」：keystore 丢失 = 自更新永久失效，备份要求见 `task-card-app-download.md` T0。

---

## 10. 不要做

- 不做静默安装、不做"后台替用户点确认"。
- 不改成 HTTP 或关闭 cleartext 限制。
- 不在业务页面里散落更新逻辑（只允许一个服务 + 一个弹窗）。
- 不要用 `version` 字符串比大小。
- 不要只改一份 AndroidManifest。
- 不要为了省事跳过 SHA-256 校验。
