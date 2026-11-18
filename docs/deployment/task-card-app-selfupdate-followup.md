# 任务卡：自更新收尾（Windows 验收、证据补齐、仓库卫生复核）

> 交给编程工具执行。本卡是 `task-card-app-selfupdate.md` 的追加卡，只补验收与证据，不重做功能。
> 仓库：`D:\netmaui\eShop`　基线分支：`fix/clientapp-release-build`
> 代码提交基线：`0df1fa9`（自更新实现）

---

## 1. 背景：评审结论

实现已提交（`3fb6eaa`…`0df1fa9`），逐项核对后，功能代码质量达标：

- 版本口径统一（`EshopVersionCode` → `ApplicationVersion` / `FileVersion`），整数比较；
- 清单校验严格（HTTPS、无 userinfo/query/fragment、sha256 必须是 64 位十六进制、`min<=code`）；
- 下载有大小与 SHA-256 校验、`.part` 隔离、已校验文件复用；
- Android 安装先校验包内 package/versionCode/versionName 与清单一致，FileProvider + 系统界面，无静默安装；
- Windows 更新器有目录白名单、重解析点拒绝、Zip Slip 防护、失败回滚并重启旧版。

**但评审发现三处缺口**（本卡就是补这三处）：

| # | 缺口 | 证据 |
|---|---|---|
| 1 | **Windows 端从未构建、从未验收** | `artifacts` 只有 `debug_...windows`，无 `release_net10.0-windows`；`dist` 无 win zip；`%LOCALAPPDATA%\Jieshanghui\ClientApp` 不存在 |
| 2 | **没有交付 12 条验收证据** | 只交付了 `docs/deployment/app-self-update.md`（发版/验收指南），没有结果记录 |
| 3 | 发布产物未忽略 | **已由架构侧修复**：`.gitignore` 加 `/dist/`、`*.apk`、`*.zip`（提交 `fc39515`）；本卡只需复核 |

架构侧已代为验证：Windows Release `-t:Rebuild` **0 错误、24 警告**（能编译，但运行时链路未验）。

---

## 2. 目标

1. Windows 端跑通完整更新链路，并留下可复核的证据；失败路径（坏包）回滚可用。
2. 补齐 12 条验收的实际输出，写进 `docs/deployment/app-self-update.md` 末尾的「验收记录」小节。
3. 确认仓库里没有任何二进制产物被跟踪。

---

## 3. 约束

- **只补验收与证据，不要为了"跑通"去改设计**。若发现真 bug，单独 commit，并在提交信息里写清触发条件。
- 不得把 APK / zip / keystore / 口令写进仓库或 PR。
- 证据必须是**命令输出原文**，不接受"已验证"。
- 一个任务一个 commit，提交信息中文。

---

## 4. 任务清单

### T1　Windows 端到端验收

准备（本机，免管理员）：

```powershell
$root = Join-Path $env:LOCALAPPDATA 'Jieshanghui\ClientApp'
# 1) 用 publish-app.ps1 -Platform windows -Version 1.0.0 -VersionCode 100 产出 zip
# 2) 解压到 current
New-Item -ItemType Directory -Force "$root\current" | Out-Null
Expand-Archive -Path .\dist\clientapp-win-1.0.0.zip -DestinationPath "$root\current"
& "$root\current\ClientApp.exe"
```

步骤：

1. 起一个本地测试清单目录（或复用 `deploy/android-update-acceptance.ps1` 的 HTTPS 思路），
   放置 `version-windows.json` 指向 1.0.1 的 zip；
2. App 启动 → 弹更新 → 下载 → 校验 → 更新器替换 → **自动重启**；
3. 确认版本变化；
4. 再做一次坏包实验：把 zip 的 `sha256` 在清单里改错一位，重复更新 → **必须回滚并重启旧版**，
   App 起来后提示"更新失败"。

**验收命令**：

```powershell
(Get-Item "$env:LOCALAPPDATA\Jieshanghui\ClientApp\current\ClientApp.exe").VersionInfo.FileVersion
Get-Content "$env:LOCALAPPDATA\Jieshanghui\ClientApp\update\apply.log" -Tail 20
Get-ChildItem "$env:LOCALAPPDATA\Jieshanghui\ClientApp\backup"
```

期望：`FileVersion` 末段等于 `versionCode`（如 `1.0.1.101`）；`apply.log` 有"已替换 current""已启动新版"；
坏包那次有"更新失败""已从 backup 恢复旧版本"。

### T2　补齐 12 条验收证据

在 `docs/deployment/app-self-update.md` 末尾新增「## 验收记录（2026-xx-xx）」，
逐条贴**实际输出**，格式如下（缺一条不算完成）：

| 条目 | 建议取证方式 |
|---|---|
| 1 版本号来源一致 | `adb shell dumpsys package com.companyname.eshop \| findstr versionCode` + 清单内容 |
| 2 24h 节流 | 服务器/本地服务访问日志中，两次冷启只出现一次 `GET version-android.json` |
| 3 下载进度 | 更新页进度变化截图或日志 |
| 4 校验失败 | 改错 sha256 后的提示 + `verified-update` 目录已清空 |
| 5 Android 安装 | 系统安装界面截图 + 装完 `dumpsys` 的 versionCode |
| 6 未授权安装 | 首次未授权时的文案 + 跳设置截图 |
| 7 Windows 更新 | T1 的 `FileVersion` 与 `apply.log` |
| 8 Windows 回滚 | T1 坏包实验的 `apply.log` 尾部 + `backup\` 目录仍在 |
| 9 强制更新 | `minVersionCode` 调高后的不可取消页面截图 |
| 10 断网/5xx | 断网启动无弹窗；服务端返回 500 时同理 |
| 11 Release 构建 | `dotnet build ... -t:Rebuild` 的两端输出尾部 |
| 12 两份 manifest | 普通包与 `-p:UseAmapMap=true` 包各装一次、各更新一次 |

> Android 侧已有实物证据（`dist\selfupdate-android-test` 下 1.0.0/1.0.1/1.0.2 三个 APK 与清单），
> 但**没有一条"更新成功"的记录**，请补上第 1/5 条的 dumpsys 输出。

### T3　仓库卫生复核

```powershell
git ls-files '*.apk' '*.zip'          # 期望为空
git status --porcelain -- dist        # 期望为空（dist 已忽略，提交 fc39515）
git log --all --oneline -- '*.apk'    # 期望空
```

若 `dist` 仍有输出，说明 `publish-app.ps1` 把产物写到了别处，补规则而不是删文件。

---

## 5. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | Windows 更新成功 | 版本变化 + `apply.log` 两条记录 |
| 2 | Windows 坏包回滚 | 从 backup 还原、旧版能启动、有失败通知 |
| 3 | 12 条证据 | 全部写进 `app-self-update.md` 的验收记录 |
| 4 | 仓库无二进制 | `git ls-files '*.apk' '*.zip'` 为空 |
| 5 | `dist/` 被忽略 | `git status -- dist` 为空 |

---

## 6. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| 更新器不起作用 | App 不在 `%LOCALAPPDATA%\Jieshanghui\ClientApp\current` 下运行 | `EnsureAvailable` 会直接抛错，按提示移动后再试 |
| 替换时拒绝访问 | 旧进程没退干净 | `apply.log` 会记"仍有客户端进程运行"，结束残留 `ClientApp.exe` 后重试 |
| 回滚后提示"更新失败" | 这是预期行为（`apply.failed` 标记） | 记录为准，不要删代码 |
| 清单改错 sha256 后下载仍成功 | 客户端复用了已校验的缓存文件 | 先删 `verified-update\update.apk` 与 `update\update.zip` 再测 |
| 验收包地图不可用 | 验收包名 `com.companyname.eshop.updateacceptance` 未登记高德 Key | 属预期，记录即可，不算 bug |

---

## 7. 涉及文件

```
docs/deployment/app-self-update.md     # 追加「验收记录」小节（本卡主要产物）
deploy/publish-app.ps1                 # 仅在发现真 bug 时改
（不改功能代码）
```

---

## 8. 交付

1. 一个 commit：`docs/deployment/app-self-update.md` 的验收记录（证据为主）。
2. 若 T1 暴露真 bug，另开 commit 修复，并在 PR 里写清触发条件与修复点。
3. PR 描述里直接贴第 4 节三条命令的输出。

---

## 9. 不要做

- 不要为了"跑通验收"降低校验（跳过 sha256、放宽清单校验）。
- 不要为了省事把清单改成 `minVersionCode=1` 之外的临时值而不还原。
- 不要把 `dist/`、APK、zip 提交进仓库。
- 不要动 `task-card-cert-grpc.md`（仍搁置）与 `map-mall/` 的下载页逻辑。
