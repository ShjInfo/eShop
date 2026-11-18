# 任务卡：开发期发布更新的便利化

> ## ✅ 已完成（2026-11-18，提交 `485649c`）
>
> T1–T5、T7、T8 均已实现并实测：`dev-secrets.ps1`（DPAPI）、`publish-app.ps1 -Bump`、
> `dev-update.ps1`（服务复用/装基线/force-stop/跟随日志）、`EshopUpdateAlwaysCheck`（Debug+属性+localhost 三重门）、
> `-Keep` 清理、`docs/deployment/dev-update-loop.md`。
> 实测：Android 一条命令发布+冷启动 160.2 秒；Windows 27.6 秒；Release 对照包两次冷启 1/0 次请求（节流未被削弱）。
>
> **T6（`-Deploy` 一键上传）未实现**——按卡里约定，它依赖华为云工单；恢复后单独补，不要与其余项混做。

> 交给编程工具执行。本卡自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　基线分支：`fix/clientapp-release-build`
> 前置：自更新功能已实现并验收（`3fb6eaa`…`b02ad57`），验收记录在 `docs/deployment/app-self-update.md`

---

## 1. 现状：调试一次更新要几步

自更新能用之后，"改一行代码 → 看手机上能否更新"这条回路目前是**七步**，每步都有手工动作：

| # | 动作 | 现在的摩擦 |
|---|---|---|
| 1 | 设 4 个签名环境变量 | 每次新开终端都要重输口令（`Read-Host`） |
| 2 | 手算版本号与 versionCode | 必须比上一版大，脚本会拒绝；忘了就得重来 |
| 3 | 起 `android-update-acceptance.ps1` | 要**另开一个窗口**，且必须保持运行 |
| 4 | 抄证书指纹 | 脚本打印指纹，人要复制粘贴进 publish 参数 |
| 5 | 跑 `publish-app.ps1`，拼 8 个参数 | 包名、两个 base、指纹、输出目录逐个给 |
| 6 | 传包 + 传清单到测试目录 | 顺序错了（先传清单）会拿到 404 |
| 7 | 手机上手动装基线包、点检查更新 | Windows 还要手工解压到 `%LOCALAPPDATA%\...\current` |

结论：**功能对了，回路太长**。开发期每天都做几次的事，值得做成两条命令。

---

## 2. 目标

1. **一条命令发一版**：`.\deploy\dev-update.ps1 -Platform android` → 自动递增版本、自动带好测试参数、自动起服务、自动装基线并拉起 App。
2. **零手工口令**：签名凭据一次性保管，之后不再输入（DPAPI 用户级加密）。
3. **零手改版本号**：从上一版清单自动递增，保留"必须递增"的防呆。
4. **看得到结果**：命令带 `-Watch` 时跟随 `logcat`（Android）或 `update\apply.log`（Windows）的更新相关行。
5. **便利不削弱生产**：测试证书、跳过节流这类开关，只能出现在验收包/调试包里。

---

## 3. 约束与禁区

- **凭据永不落明文、永不进仓库**：用 DPAPI（`Export-Clixml` / `ConvertFrom-SecureString`）存到
  `%LOCALAPPDATA%\Jieshanghui\dev\signing.xml`，仅当前用户可解。
- **测试证书钉死仍限两个条件**：包名 `com.companyname.eshop.updateacceptance` + `localhost`。
  不要把钉死逻辑放宽到正式包名或任意主机。
- **跳过节流只允许调试包**：通过构建属性注入，生产构建不带该属性；本卡验收要证明生产包仍节流。
- 测试 HTTP 服务只监听回环（loopback），不对外暴露。
- 一个任务一个 commit，提交信息中文，附实际输出（含耗时）。

---

## 4. 任务清单

### T1　签名凭据保管

新增 `deploy/dev-secrets.ps1`：

```powershell
.\deploy\dev-secrets.ps1 -Set      # 交互输入 keystore 路径、别名、口令，DPAPI 加密存本地
.\deploy\dev-secrets.ps1 -Show     # 只显示 keystore 路径与别名，不显示口令
.\deploy\dev-secrets.ps1 -Clear    # 删除本地凭据文件
```

- 存储位置：`%LOCALAPPDATA%\Jieshanghui\dev\signing.xml`（`Export-Clixml`，DPAPI 自动加密 SecureString）；
- `publish-app.ps1` 增加 `-SigningStore`（默认读上面这个文件）：文件存在就自动注入四个环境变量，
  脚本结束（`finally`）时清除；
- 文件不存在时保持现有行为（要求外部环境变量），**不要静默失败**。

### T2　版本号自动递增

`publish-app.ps1` 增加 `-Bump major|minor|patch|revision`：

- 从 `-OutputDir` 里已有的 `version-<platform>.json` 读上一版；
  规则：`versionCode + 1`，`version` 对应位 + 1（`-Bump patch` 时 `1.0.4 → 1.0.5`）；
- 上一版清单不存在、又没给 `-Version`/`-VersionCode` 时，**报错并要求显式给值**（首次发布不允许猜）；
- 保留现有"版本名与版本代码都必须递增"的检查，作为第二道闸。

### T3　一条命令跑通 Android 更新回路

新增 `deploy/dev-update.ps1`：

```powershell
.\deploy\dev-update.ps1 -Platform android -Bump -Watch
```

行为：

1. 读凭据（T1）→ 设环境变量；
2. 检查 18443 上的测试服务是否在跑，没跑就**后台启动**（复用/重构
   `deploy/android-update-acceptance.ps1` 里的 Kestrel 逻辑，把证书与指纹生成抽成函数）；
3. 自动带上验收参数：`-AndroidApplicationId ...updateacceptance`、两个 base 指本机、
   `-AndroidTestCertificateSha256` 用刚算出的指纹、`-OutputDir dist\selfupdate-android-test`；
4. 调 `publish-app.ps1 -Bump`；
5. 设备侧：`adb devices` 校验 → 若未装验收包，用**上一版 APK** `adb install` 作基线 →
   `am force-stop` → `am start`；
6. `-Watch` 时 `adb logcat -s` 过滤更新相关标签，Ctrl+C 退出；
7. `finally` 清除签名环境变量。

**验收**：从干净终端开始，**两条命令**（先 `dev-secrets -Set` 一次；之后每次只一条）到手机上出现更新提示；
把耗时记下来（目标 ≤ 5 分钟，构建占大头）。

### T4　Windows 同款

`.\deploy\dev-update.ps1 -Platform windows -Bump -Watch`：

- 本地起 18444 HTTPS 测试服务（复用 T3 的服务器函数）；
- 首次：publish → 解压到 `%LOCALAPPDATA%\Jieshanghui\ClientApp\current` → 启动；
- 之后：直接 publish 新版本，让 App 自己走更新；`-Watch` 跟随 `update\apply.log`。

### T5　调试开关：跳过 24h 节流

- `ClientApp.csproj` 增加构建属性 `EshopUpdateAlwaysCheck`（默认空）；
- `AppUpdateService.CheckAsync` 里：该元数据为 `true` 时**忽略节流**（手动检查本来就不受限）；
- `dev-update.ps1` 构建时带 `-p:EshopUpdateAlwaysCheck=true`；
- **验收**：调试包连续两次冷启各请求一次清单；正式构建（不带该属性）仍只请求一次。

### T6　一键发到服务器（可选，等华为云工单）

`publish-app.ps1 -Deploy -ServerRoot <站点根>`：

- scp 上传：**先传包与下载页，最后传清单**（顺序反了会让用户拿到 404）；
- 上传后做一次 `curl` 自检：清单可读、包的 `Content-Length` 与本地一致；
- 失败时不要留半套：清单是最后一步，失败就还是旧清单；
- 服务器根路径不写死，从参数或 `dev-secrets` 里取。

> 这条依赖服务器可达；华为云工单未结束前可以先实现但标记为"未演练"。

### T7　磁盘清理

`dist\` 已经 152MB，每次发版再加 40–60MB。

- `dev-update.ps1` 结束前按 `-Keep 3` 保留最近 N 个版本的包与清单，其余删除；
- 默认保留 3，`-Keep 0` 表示不清理；
- **不要动** `dist` 以外的东西，也不要删 `.publish.lock` 之外的非本脚本产物。

### T8　文档

新增 `docs/deployment/dev-update-loop.md`：

- 第一次配置（`dev-secrets -Set`、adb 授权、证书生成）；
- 日常命令（Android / Windows 各一条）；
- 版本号规则（`version` 与 `versionCode` 为什么必须同时增）；
- 常见问题：无设备、未授权、证书过期、清单 404、更新后版本没变。

---

## 5. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | 凭据保管 | 设置一次后，新终端无需再输口令；文件是本机用户级加密 |
| 2 | 自动递增 | `-Bump` 后清单版本与代码都 +1，且旧检查仍能拦截回退 |
| 3 | Android 一条命令 | 干净终端下一条命令到手机出现更新提示 |
| 4 | Windows 一条命令 | 同上，且 `update\apply.log` 有替换记录 |
| 5 | 节流开关 | 调试包每次查；正式包仍 24h 一次 |
| 6 | 生产不被削弱 | 证书钉死仍限 acceptance 包名 + localhost；正式构建无调试属性 |
| 7 | 磁盘清理 | `-Keep 3` 后目录只剩最近 3 版 |
| 8 | 文档 | 新人照文档能在 10 分钟内跑通一次更新 |

---

## 6. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| 新终端又提示输口令 | `dev-secrets` 没被调用，或凭据文件在别的用户下 | 检查 `%LOCALAPPDATA%\Jieshanghui\dev\signing.xml` 是否存在、是否当前用户可解 |
| `adb devices` 空 | USB 调试未开、线材、驱动 | 文档写清检查顺序；脚本给明确报错，不要静默跳过 |
| 测试服务端口被占 | 上一个窗口还开着 | 脚本先探端口：已在跑就复用，不再启动 |
| 手机上一直"已是最新" | 24h 节流生效 | 用 `-p:EshopUpdateAlwaysCheck=true` 的包，或点设置页手动检查 |
| 更新后版本没变 | 装的还是同一 versionCode，或清单未更新 | 检查 `versionCode` 是否真的递增、清单是否已写入 |
| 证书过期（14 天） | 自签证书有效期短 | 脚本检测过期后自动重签，并提示**旧验收包需重建**（指纹变了） |
| `dist` 越来越大 | 每版 40–60MB | T7 的 `-Keep` 清理 |

---

## 7. 涉及文件

```
deploy/dev-secrets.ps1           # 新增：凭据保管
deploy/dev-update.ps1            # 新增：一条命令入口（Android/Windows）
deploy/android-update-acceptance.ps1   # 重构：抽出证书/服务器函数供复用
deploy/publish-app.ps1           # 增加 -Bump / -SigningStore / -Deploy / -Keep
src/ClientApp/ClientApp.csproj   # 新增 EshopUpdateAlwaysCheck 属性
src/ClientApp/Services/Updates/AppUpdateService.cs  # 节流开关
docs/deployment/dev-update-loop.md  # 新增：日常回路文档
```

---

## 8. 交付

1. 按 T1–T8 分 commit。
2. PR 描述附：一条命令的完整输出（含构建耗时）、手机上更新提示的截图或 `dumpsys` 前后版本、
   Windows 的 `apply.log` 片段、"生产包仍节流"的对照结果。
3. 单独写一节「这条回路现在多长」：从改完代码到手机上看到新版本，手工步数从 7 降到几条、耗时多少。

---

## 9. 不要做

- 不要把口令写进脚本、`.ps1` 默认值、环境变量持久化（用户级/机器级环境变量也不行）。
- 不要放宽证书钉死的条件（包名与主机两个限定必须都在）。
- 不要让 `-Bump` 自动用于生产发布而不确认（生产发版仍应显式给版本或二次确认）。
- 不要把测试服务的端口暴露到 `0.0.0.0`。
- 不要为提速而改变正式包的构建参数（调试包可以不同，但**签名必须与正式一致**）。
