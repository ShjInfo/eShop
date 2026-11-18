# 任务卡：备案等待期的准备与包名定型

> 交给编程工具执行。本卡自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　基线分支：`fix/clientapp-release-build`
> 背景：网站 ICP 备案已提交（华为云），审批 7–20 工作日；域名当前对外被阻断，
> **所有对外发布冻结**，但备案材料与包名必须现在定死。

---

## 1. 为什么现在必须做

App 备案要求填写 **App 包名**，且包名必须与备案一致；事后改名要做备案变更，而 Android 侧
**换包名等于换一个 App**——老用户装不上更新、应用数据不迁移。

现在只有几台验收机装过，卸载重装即可；等备案下来、正式分发之后再改，代价等于重做一个 App。

其它等待期事项（材料、图标、隐私政策链接）都必须赶在提交 App 备案前就绪，否则会被驳回重排。

---

## 2. 目标

1. 包名定型并全仓一致，验收包名同步切换；已装设备有明确处置说明。
2. 备案表单所需素材（图标、名称、功能描述、域名列表、隐私政策 URL）齐备且与实际一致。
3. 备案等待期内可独立验证的回路（本地更新）保持可用。
4. 拿到备案号后，按一张明确的顺序表恢复对外发布。

---

## 3. 约束与禁区

- **不要为了"先能用"去改端口、用 IP 直连对外**——绕备案，被查到会连已备案域名一起处置。
- **不要换服务器或公网 IP、不要改解析指向**（备案绑定接入，管局核查解析异常会驳回）。
- 包名一旦提交备案不得再改；本卡完成后在 `status.md` 记下最终值。
- 不涉及证书与 gRPC 站点的实施（属 `task-card-cert-grpc.md`，仍搁置）。
- 一个任务一个 commit，提交信息中文。

---

## 4. 任务清单

### T1　包名定型（本卡最重要的一项）

> **已定：`cn.jieshanghui.app`**（2026-11-18 用户确认）；验收包名为 `cn.jieshanghui.app.updateacceptance`。
> 不要再询问、不要另选值——包名一旦备案不可更改。

1. `src/ClientApp/ClientApp.csproj`：`<ApplicationId>` 改为新包名（Android 专用；Windows 那个 GUID 不动）；
2. 验收包名：`com.companyname.eshop.updateacceptance` 全仓替换为新包名的 `.updateacceptance` 变体，涉及
   `deploy/publish-app.ps1` 的默认值与校验、`deploy/dev-update.ps1` 里的 `$app` 常量、csproj 中
   `ApplicationId == '...updateacceptance'` 的条件判断；
3. **`AppUpdateService` 里有一处硬编码包名**（验收证书钉死判断 `AppInfo.Current.PackageName == "com.companyname.eshop.updateacceptance"`），
   必须同步，否则验收包会失去证书钉死能力；
4. **高德地图 Key 按包名 + SHA1 登记**：**已完成**（2026-11-18，在原 Key 上追加了新包名
   `cn.jieshanghui.app` + 发布版 SHA1 + 调试版 SHA1）。**Key 字符串未变**，所以
   `AMAP_ANDROID_API_KEY` 环境变量不要动；旧包名先留在 Key 里，等新包验证通过再删；
5. 已装设备：说明"卸载旧包再装新包"，数据不迁移；验收机上的旧验收包一并卸载；
6. `ClientApp.csproj` 里 `ValidateAmapConfiguration` 的报错文案仍写着 `com.companyname.eshop`，
   改包名时一并更新，否则以后报错会把人带向错误方向。

**验收**：

```powershell
# 包名与版本
& "$env:ANDROID_HOME\build-tools\<版本>\aapt.exe" dump badging <apk> | Select-String "package: name="
# 期望 package: name='cn.jieshanghui.app'
```

- 新旧包名可同时安装、互不覆盖；
- 新包内自更新链路仍可用（同一包名内 versionCode 递增）；
- 地图正常（高德 Key 生效）。

### T2　隐私政策做成可访问页面

`docs/隐私政策.md` 现在只是仓库文档，App 备案要填链接、抽检要能在 App 内打开。

1. 生成静态页（沿用 `map-mall/` 的样式即可），落到站点 `/privacy/`；
2. App 内「设置 → 关于」增加「隐私政策」入口（用系统浏览器或内置 WebView 打开 `https://jieshanghui.cn/privacy/`）；
3. 页面首次上线时间受备案阻塞——**先做好，等域名放行后第一时间上传**，再提交 App 备案。

### T3　备案表单素材

整理成 `docs/deployment/app-filing.md`（表格形式，供直接抄进表单）：

| 字段 | 值 |
|---|---|
| App 名称 | 街商汇 |
| 包名 | 新包名（T1 定稿） |
| 版本 | 当前发布版本 |
| 功能描述 | 一段话，说明"本地生活电商：附近店铺、商品浏览、下单、到店自提"（不要写支付/金融类敏感词，除非确实有） |
| 域名 | `jieshanghui.cn`、`m.jieshanghui.cn`、`grpc.jieshanghui.cn` |
| 隐私政策 | `https://jieshanghui.cn/privacy/` |
| 图标 | 512×512 PNG（从 `img/` 里取正式版） |
| 主体 | 营业执照信息，与域名实名、ICP 备案主体**三者一致** |

**验收**：表中每一项都能在仓库或线上找到对应实物，没有"待定"。

### T4　接入冻结核对

```powershell
# 服务器剩余时长（华为云控制台确认）≥ 3 个月
# 解析快照：四条 A 记录都指向 1.94.227.232
```

把当前解析快照写进 `docs/deployment/app-filing.md`，备案期间每次改动都对一遍。

### T5　本地更新回路确认（不依赖域名）

```powershell
pwsh -v
pwsh -File .\deploy\dev-update.ps1 -Platform android -Watch
```

**验收**：手机上出现更新提示并完成一次安装；记录耗时。这是备案期间唯一可用的联调方式。

### T6　备案通过后的恢复顺序（写进文档，不执行）

`docs/deployment/app-filing.md` 增加一节「放行后按此顺序恢复」：

1. 站点页脚展示 ICP 备案号（工信部要求）；
2. 上传 `/download/`（**先包与页面，最后清单**）；
3. 泛域名证书（DNS-01，见 `task-card-cert-grpc.md`）；
4. gRPC 站点；
5. 生产发布演练（`task-card-closeout.md` T6）；
6. 提交 App 备案（此时隐私政策链接可访问、域名可访问，符合表单要求）；
7. 全面验收：平台站 / 移动 BFF / gRPC / 下载页 / 自更新。

> 注：备案通过后 80 端口会被放行，HTTP-01 又可用；但既然已选 DNS-01，不必回头改。

---

## 5. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | 包名 | 全仓一致，`aapt dump badging` 输出 `package: name='cn.jieshanghui.app'` |
| 2 | 验收包 | 新旧包名不冲突；`publish-app.ps1` 校验仍生效 |
| 3 | 证书钉死 | `AppUpdateService` 中的包名判断已同步 |
| 4 | 地图 | 高德控制台已登记新包名，真机地图正常 |
| 5 | 隐私政策 | 页面与 App 内入口都就绪（待域名放行后上线） |
| 6 | 备案素材 | `app-filing.md` 无"待定"项 |
| 7 | 冻结 | 服务器 / IP / 解析未变 |
| 8 | 本地回路 | `dev-update.ps1` 一次成功，记录耗时 |

---

## 6. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| 装新包后旧 App 还在、数据不通 | 包名变了等于另一个 App | 预期行为，卸载旧包；文档写清 |
| 地图白屏 | 高德 Key 按包名 + SHA1 登记 | 控制台加新包名，重新打包 |
| 验收包拿不到本地更新 | `AppUpdateService` 的包名硬编码没改 | 按 T1-3 同步 |
| 备案被驳回"主体不一致" | 营业执照 / 域名实名 / 备案主体三者不同 | 提交前逐项核对 |
| 备案被驳回"网站无法访问" | 域名未放行就提交 | 等 ICP 下来、站点可访问后再提 App 备案 |
| 备案期间手滑改了 IP | 绑定关系失效需变更 | 冻结接入，改动一律记档 |

---

## 7. 涉及文件

```
src/ClientApp/ClientApp.csproj                              # ApplicationId
src/ClientApp/Services/Updates/AppUpdateService.cs          # 验收包名硬编码
deploy/publish-app.ps1                                      # 验收包名默认值与校验
deploy/dev-update.ps1                                       # $app 常量
map-mall/privacy/index.html                                 # 新增（隐私政策静态页）
src/ClientApp/Views/SettingsView.xaml(.cs)                  # 隐私政策入口
docs/deployment/app-filing.md                               # 新增（表单素材 + 恢复顺序）
docs/deployment/status.md                                   # 记录最终包名
```

---

## 8. 交付

1. 按 T1–T5 分 commit；T6 只写文档不执行。
2. PR 描述附：`aapt dump badging` 输出、新旧包名共存安装截图、`dev-update` 一次成功的时间。
3. 明确写出「包名最终值」，并说明它对后续 App 备案的约束。

---

## 9. 不要做

- 不要自行决定包名（必须与用户确认）。
- 不要在备案期间改服务器、IP、解析指向。
- 不要用 IP 直连或换端口的方式让域名"先能用"。
- 不要把隐私政策页面放在需要登录才能访问的位置。
