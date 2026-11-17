# 任务卡：App 下载页上线（打包、发布、验证）

> 交给编程工具执行。本卡自包含，不需要额外上下文。
> 仓库：`D:\netmaui\eShop`　服务器：`root@1.94.227.232`（已配公钥）
> 基线分支：`fix/clientapp-release-build`

---

## 1. 背景与现状（2026-11-17 23:30 实测）

站点 `https://jieshanghui.cn/` 是**云服务器 nginx 直接读磁盘的静态目录**，不是走隧道：

```
/            -> 200  Server: nginx/1.24.0 (Ubuntu)  <title>淘街 · 地图导航版淘宝（Demo）</title>
/index.html  -> 200  同上
/download    -> 404
```

也就是说：下载页要落在服务器磁盘上，**不需要改 frp、不需要动应用服务**。

已完成、可直接复用的素材（提交 `332f967`）：

| 文件 | 说明 |
|---|---|
| `map-mall/download/index.html` | 下载页，自包含无外部依赖，移动端优先；读同目录 `version.json` 填版本/大小/SHA-256；按钮链 `clientapp-latest.apk` |
| `deploy/publish-app.ps1` | 打包 Android Release（`MapProvider=Amap`、可指定 ABI、三个对外基址），复制出带版本号文件与 `clientapp-latest.apk`，生成 `version.json`，缺签名变量时拒绝执行 |
| `map-mall/index.html` | 导航加了「下载 App」入口（**这份 23:30 才第一次入 git，线上那份可能领先，见 T5**） |

签名：csproj 从环境变量取，仓库里有 `eshop-release.keystore`，**密码只有用户知道**：

```
ESHOP_ANDROID_KEYSTORE   keystore 路径
ESHOP_ANDROID_STOREPASS  店铺密码
ESHOP_ANDROID_KEYALIAS   别名
ESHOP_ANDROID_KEYPASS    密钥密码（可留空，复用店铺密码）
```

---

## 2. 目标（全部满足才算完成）

1. 产出**已签名**的 arm64 APK，版本号可指定，内部版本名与下载页显示一致。
2. `dist\download\` 四件套齐全且自洽：`index.html`、`clientapp-<版本>.apk`、`clientapp-latest.apk`、`version.json`。
3. 上传到站点根目录的 `download/`，`https://jieshanghui.cn/download/` 可打开、可下载、哈希对得上。
4. **真机闭环**：手机扫码/输入地址 → 下载 → 安装 → 打开 → 登录成功。

---

## 3. 约束与禁区

- **不提交** APK、keystore、任何密码到仓库；`dist/` 应加入 `.gitignore`。
- 不改 nginx 现有站点的其它 location，只新增静态目录与（可选的）apk MIME。
- **不要用 `dist` 整体覆盖站点根**——那会盖掉线上 `index.html` 和 `assets/`。
- 不要动 frp、证书、网关配置；本卡与隧道无关。
- 一个任务一个 commit，提交信息中文，附**实际命令输出**（不接受"已验证"）。

---

## 4. 任务清单

### T0　重新生成签名钥匙（已定方案 B，2026-11-17 确认）

Android 签名不是 CA 证书，是自签密钥对；证书主体里的公司名与域名只是展示字段。真正的硬约束是
**同一把钥匙必须永久复用**，否则已安装的应用无法覆盖升级。

用户已确认：**重新生成一把**，前提是还没发给真实用户（只内部装过）。生成后立即生效，旧钥匙作废。

**前置动作（一次性）**

1. 旧 `eshop-release.keystore` 虽然还在 git 历史里，但从此**不再用于任何签名**；
2. 把 keystore 移出仓库：生成到仓库外的私有目录（示例 `D:\netmaui\secrets\`），
   仓库里执行 `git rm --cached eshop-release.keystore` 并把该文件加进 `.gitignore`；
3. 通知装过旧测试包的设备：**先卸载再装新包**（签名变了，无法覆盖升级）。

**生成（仓库外目录执行，Windows cmd）**

```bat
keytool -genkeypair -v -keystore D:\netmaui\secrets\eshop-release.keystore -alias jieshanghui ^
  -keyalg RSA -keysize 2048 -validity 10000 ^
  -dname "CN=jieshanghui.cn, OU=Jieshanghui, O=Xingcheng Shanhaijing Information Technology Co Ltd, L=Huludao, ST=Liaoning, C=CN"
```

- `-dname` 用**英文/拼音**，不要写中文（keytool 与终端编码容易出错）。中文主体记录进文档，不写进证书；
- `CN` 用域名、`O` 用公司英文名、`OU` 用产品名，符合惯例即可，不影响安装与升级；
- `validity 10000` 天 ≈ 27 年（Google 要求 ≥25 年）；
- 交互式输入密码：storepass 与 keypass 建议设成同一个 32 位随机串，**>6 位**。

**备份（缺一不可）**

- keystore 文件与密码**分开存放**：一个进密码管理器，一个进离线备份（U 盘/网盘加密包）；
- 钥匙丢了 = 永远无法更新已安装的应用，只能换包名重新发，等于重新开始；
- 把别名 `jieshanghui` 与证书 SHA-256 指纹记进 `docs/deployment/android-signing.md`（只记指纹，不记密码）。

**验收**

```bat
keytool -list -v -keystore D:\netmaui\secrets\eshop-release.keystore -storepass <密码>
```

期望：别名 `jieshanghui`，`Valid from ... until ...` 约 27 年，`SHA256:` 指纹与文档一致；
`git ls-files eshop-release.keystore` 输出为空（文件已移出仓库）。

---
### T1　打包

```powershell
$env:ESHOP_ANDROID_KEYSTORE = 'D:\netmaui\eShop\eshop-release.keystore'
$env:ESHOP_ANDROID_STOREPASS = '<用户提供>'
$env:ESHOP_ANDROID_KEYALIAS  = '<以 keystore 实际别名为准，可用 keytool -list 查>'
$env:ESHOP_ANDROID_KEYPASS   = '<用户提供>'
.\deploy\publish-app.ps1 -Version 1.0.3
```

脚本已在 `332f967` 里，逻辑是：publish → 找 `*-Signed.apk` → 复制两份 → 算 SHA-256 → 写 `version.json` → 打印上传命令。

验收：

- `dist\download\` 四个文件都存在；
- `clientapp-latest.apk` 与 `clientapp-<版本>.apk` 哈希一致；
- `version.json` 的 `sha256`/`size` 与 `Get-FileHash`、文件长度一致；
- 日志里用的是 `*-Signed.apk`，不是未签名包（未签名包真机会报「解析包出错」）。

### T2　摸清站点根目录

```bash
nginx -T | grep -nE '^\s*(root|server_name)\s' | head -40
ls -la <推断出的站点根>
```

确认：站点根路径、`download/` 是否已存在、根目录下的 `index.html` 与仓库版本是否一致（`diff` 或比对 `<title>` 与关键片段）。

**这一步的产出要写进 PR**：如果线上 `index.html` 与仓库不一致，先停下来说明差异，不要直接覆盖。

### T3　上传

```bash
mkdir -p <站点根>/download
scp -r dist/download/* root@1.94.227.232:<站点根>/download/
ssh root@1.94.227.232 "chmod -R a+r <站点根>/download && ls -l <站点根>/download"
```

可选（让 apk 有正确 MIME，便于部分 Android 浏览器直接识别）：

```nginx
# http 块内
types { application/vnd.android.package-archive apk; }
```

改完 `nginx -t && nginx -s reload`。

### T4　验证

```bash
curl -sk -o /dev/null -w '%{http_code} %{content_type}\n' https://jieshanghui.cn/download/
curl -sk -o /dev/null -w '%{http_code} %{size_download} %{content_type}\n' https://jieshanghui.cn/download/clientapp-latest.apk
curl -sk https://jieshanghui.cn/download/version.json
```

期望：页面 200 `text/html`；APK 200，`size_download` 与本地文件一致；`version.json` 内容与打包时一致。

再在**手机上**走完整闭环：打开 `https://jieshanghui.cn/download/` → 看到版本号/大小 → 点下载 → 安装 → 登录。

### T5　首页入口（有条件）

只有当 T2 确认线上 `index.html` 与仓库版本一致（或已把线上改动合并回仓库）时，才把「下载 App」入口随首页一起上传。仓库里那行是：

```html
<a class="navlink" href="download/">下载 App</a>
```

不一致就先别动首页，下载页本身已经能用。

---

## 5. 验收总表

| # | 检查 | 期望 |
|---|---|---|
| 1 | `dist\download\` | 四个文件齐全，哈希自洽 |
| 2 | APK 是否签名 | 日志显示用的是 `*-Signed.apk` |
| 3 | `/download/` | 200 `text/html`，页面显示版本号与大小 |
| 4 | `/download/clientapp-latest.apk` | 200，字节数与本地一致 |
| 5 | `/download/version.json` | 与打包输出一致 |
| 6 | 手机实机 | 下载 → 安装 → 打开 → 登录成功 |
| 7 | 仓库 | `git status` 里没有 APK / keystore / 密码 |

---

## 6. 已知坑

| 现象 | 原因 | 处理 |
|---|---|---|
| 页面能开但点下载 404 | 只传了 `index.html`，页面用相对路径链 apk | 整个 `download/` 目录一起传 |
| 手机「解析包出错」 | 用了未签名包，或 ABI 不匹配 | 确认 `*-Signed.apk`；老机型需补 `android-arm` |
| 下载速度极慢 | 3M 上行 ≈ 375KB/s，52MB 单人约 2.5 分钟 | 试水可接受；对外推广前迁 OBS/CDN，按钮改 302 |
| 手机看到旧版本号 | 浏览器缓存了 `version.json` | 页面已带 `cache: no-store`；必要时加 `?v=<时间戳>` |
| 首页被覆盖成旧版 | 线上 `index.html` 领先仓库 | T2 先比对，别整目录覆盖 |
| `nginx -T` 看不到 root | 站点用 `alias` 或宝塔的 include 拆分 | 顺着 `include` 找，或直接看 `宝塔面板 → 网站 → 根目录` |

---

## 7. 涉及文件

```
map-mall/download/index.html      # 下载页（已备）
deploy/publish-app.ps1            # 打包脚本（已备）
map-mall/index.html               # 首页入口（有条件，见 T5）
.gitignore                        # 新增 dist/
```

服务器侧：`<站点根>/download/`、可选 `types { ... apk; }`。

---

## 8. 交付

1. 按 T1–T5 分 commit（打包与上传不产生 commit，产出记录进 PR）。
2. PR 描述附：publish 输出尾部、`dist\download\` 列表、三条 curl 的实际输出、手机闭环结论。
3. 列出**需要用户提供/确认**的三项：新 keystore 的密码（T0）、站点根路径、首页是否一起更新。
4. 明确写出回滚方式：删掉 `<站点根>/download/` 即可，不影响其它任何东西。

---

## 9. 不要做

- 不要把 APK、keystore、密码提交进仓库。
- 不要用 `dist` 覆盖站点根目录。
- 不要为了提速去动隧道或证书——这是纯静态文件。
- 不要在没比对线上首页的情况下直接上传 `map-mall/index.html`。
