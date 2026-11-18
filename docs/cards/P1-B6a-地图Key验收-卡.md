# P1-B6a-地图Key验收 卡

- **来源**：Android/Web 两个高德 Key 已配置，需验证真实底图
- **前置**：`c7be7c7`；Android key 已设 `AMAP_ANDROID_API_KEY`；Web key 已写入 `PlatformAdmin.API/appsettings.Development.json`（gitignored）
- **估算**：0.5–1 人日
- **目标**：两端都用真实高德底图跑通 Pin/气泡/右窗/Catalog，不再白屏或回退列表。

---

## 一、Android

### 构建

```
$env:AMAP_ANDROID_API_KEY = "4cfcfc53db00ca55e12ebde25ec583cc"   # 若当前进程没有
dotnet build src/ClientApp/ClientApp.csproj -f net10.0-android -c Debug \
  -p:MapProvider=Amap -p:RuntimeIdentifier=android-arm64
```

安装到 Xiaomi 2411DRN47C（USB）：

```
adb install -r <apk>
```

### 验收

- [ ] 打开地图，**高德底图正常渲染，不白屏**。
- [ ] 附近店铺 Pin 出现；点 Pin 出带箭头气泡。
- [ ] 气泡内容：封面、店名、距离、评分、营业、主营产品、关闭。
- [ ] 拖动/缩放，气泡跟随。
- [ ] 主营产品右窗只主图 + 名称；点商品进 Catalog。
- [ ] 关闭/点空白行为正常。

### 白屏排查

依次查：

1. 包名是否为 `com.companyname.eshop`；
2. 高德控制台是否填了**当前签名**的 SHA1（Debug/Release 都要）；
3. `AMAP_ANDROID_API_KEY` 是否在**构建进程**可见；
4. logcat 里高德鉴权错误（`AMap`/`auth`/`INVALID_USER_KEY`）。

## 二、Windows Web

### 启动

用**当前源码**重建并启动 `PlatformAdmin.API`（不是 56598 的旧 D3b 构建），确认它加载 `appsettings.Development.json`。

### 验收

- [ ] `GET /map-config` 返回 200，JSON 含 `key` 和 `securityJsCode`（日志里脱敏，不打印完整值）。
- [ ] Windows 客户端地图页不再显示“Windows 地图待开通”。
- [ ] WebView2 加载真实高德底图，店铺 Pin 正确。
- [ ] 点 Pin 出带箭头 HTML 气泡。
- [ ] 主营产品右侧 HTML 小窗，只主图 + 名称。
- [ ] 点商品导航到 Catalog，目标商品可见。
- [ ] 关闭/点空白行为正常。

### 失败排查

- `INVALID_USER_DOMAIN`：高德控制台域名白名单没包含加载 `map.html` 的网关域名；
- `INVALID_USER_SCODE`：安全密钥没配或没在 JS 加载前设置；
- `map-config` 404：PlatformAdmin 还是旧构建，或路由没挂上。

## 三、通用

- [ ] Windows/Android 构建 0 错误；Android 既有 XA4301 警告需说明。
- [ ] 不把 Key/安全密钥写入仓库、日志、截图。
- [ ] 两端截图各附；结果写 `.codex/inbox/b6a-key-accept.md`。
- [ ] 不缓存/代理高德瓦片。

## 四、不做

- 不改业务逻辑；
- 不改高德 SDK 版本；
- 不提交密钥；
- 不做 B6b 的 Catalog 标头/商品焦点。

## 五、说明

Android Key 绑定「包名 + SHA1」；Web Key 绑定「域名白名单」。两项任一对不上，表现都是白屏/回退，不是代码问题。
