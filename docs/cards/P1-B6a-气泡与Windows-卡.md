# P1-B6a-气泡与Windows 卡

- **来源**：B6a-修正评审中“前版未改”的功能
- **前置**：`ccdff91`（右滑窗已通过）
- **估算**：3.5 人日（Android 气泡 1 + Windows WebView 2.5）
- **目标**：Android 店铺卡改成带箭头的原生气泡；Windows 用 WebView2 加载高德 JS 地图；两端保留“小窗只主图+名称、点商品进 Catalog”。

---

## 〇、前版已做/未做

已做（`ccdff91`）：

- 主营产品小窗只显示主图 + 名称；
- 点商品进 `Catalog?shopId=...&productId=...`；
- 收起只关小窗；点地图空白卡片和小窗一起关；
- 空/失败提示。

未做（本卡）：

- Android 仍是**固定行**，没有带箭头的气泡；
- Windows 仍是**列表**，没有地图；
- Windows 的卡片/小窗未实现。

## 一、Android：原生 InfoWindow 气泡

- 用 AMap `Marker` 的 `InfoWindowAdapter` 自定义布局；
- 气泡带**箭头**、锚定 Pin，位置由 SDK 计算，始终在地图上层；
- 内容：封面、店名、距离、评分、营业、“主营产品”、“关闭”；
- 点按钮通过 bridge 回调 `MapViewModel`；
- 拖动/缩放时跟随；点地图空白关闭；
- 小窗沿用前版：右侧滑出，只主图 + 名称，点商品进 Catalog。

回退：若原生 InfoWindow 放不下控件，用 MAUI 覆盖层 + `Projection.ToScreenLocation`，但必须在 Xiaomi 2411DRN47C 真机确认不被地图盖住；不行回原生。

## 二、Windows：WebView2 + 高德 JS

- 新增 `PlatformAdmin.API/wwwroot/map.html`，用高德 JS API 2.0；
- 复用 `shop-location.html` 的 key/域名/通信模式；
- MAUI 侧 `WebView` 加载 `map.html`；`EvaluateJavaScriptAsync("window.eshopSetShops([...])")` 下发店铺；
- JS → MAUI：`eshop-map://pin?shopId=...`、`eshop-map://product?shopId=...&productId=...`，MAUI `Navigating` 拦截；
- 卡片/小窗放 HTML 内：`InfoWindow` 气泡 + 右侧 HTML 面板（只主图 + 名称）；
- 点商品由 MAUI 导航 `Catalog`；关闭/空白与 Android 一致；
- **不缓存、不代理高德瓦片**。

回退：key/域名被拒或 WebView2 加载失败时，保留列表卡片，并在卡上标注“Windows 地图待开通”。

## 三、两端一致

- 主营产品小窗只主图 + 名称，无价格/按钮/加购；
- 点商品 → `Catalog?shopId=...&productId=...`，不进 `ShopWorkspace`；
- 关闭回气泡/卡片；点地图空白全关；
- 空/失败只显示状态，不阻塞卡片。

## 四、代码范围

- Android：`AmapMapHandler`/`NativeMap` 的 InfoWindowAdapter、Pin 选中、气泡开关；
- Windows：`MapView` 的 WebView2 宿主、`map.html`、JS bridge；
- `MapViewModel.Featured.cs`：保持 Catalog 路由；
- 测试：气泡锚点/跟随、开小窗不跳页、点商品进 Catalog、关闭/空白、Windows JS 地图。

## 五、不做

- 不改右滑窗“只主图+名称”的口径；
- 不新建店铺主页；
- 不做 B6b 的 Catalog 标头/返回/商品焦点；
- 不改高德 SDK 版本；
- 不缓存/代理瓦片。

## 六、验收

### Android

- [ ] 点 Pin 出现带箭头的气泡，箭头指向该店，气泡在地图上层。
- [ ] 拖动/缩放，气泡跟随，不漂移。
- [ ] 气泡内容完整；点“主营产品”开右滑窗，只主图 + 名称。
- [ ] 点商品进 `Catalog?shopId=...&productId=...`。
- [ ] 关闭回气泡；点地图空白全关。

### Windows

- [ ] WebView2 加载 `map.html`，高德 JS 地图正常显示（key/域名不被拒）。
- [ ] 店铺 Pin 正确；点 Pin 出带箭头气泡。
- [ ] “主营产品”开右侧 HTML 小窗，只主图 + 名称。
- [ ] 点商品导航 `Catalog`。
- [ ] 关闭/空白行为一致。

### 通用

- [ ] 真机（Xiaomi 2411DRN47C）与 Windows 各附截图。
- [ ] 构建 0 错误；Windows 0 警告；Android 既有 XA4301 警告需说明。
- [ ] 不缓存/代理高德瓦片。

## 七、说明

本卡只补“前版未改”的气泡与 Windows 地图；B6b 负责 Catalog 店铺模式的标头、返回、商品焦点。
