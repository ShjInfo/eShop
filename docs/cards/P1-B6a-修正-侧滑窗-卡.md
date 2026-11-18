# P1-B6a-修正 卡 · 店铺气泡、侧滑窗与 Windows WebView 地图

- **来源**：B6a 真机验收的口径修正 + Windows 地图方案
- **前置**：`414b822`
- **估算**：5 人日（气泡 1 + 侧滑窗 1.5 + Windows WebView 2.5）
- **目标**：Android 用带箭头的原生气泡；Windows 用 WebView2 加载高德 JS 地图；主营产品走右侧滑小窗，窗内只放主图 + 名称；所有操作进 Catalog。

---

## 〇、现状与先例

- Android 现在是地图上方**固定行**，不是气泡；`FeaturedDrawer` 是下方纵向抽屉，带价格/按钮；点商品进 `ShopWorkspace`。
- Windows 现在只有列表，没有地图。
- **已有先例**：`ShopLocationPickerView` 用 `WebView` 加载 `PlatformAdmin.API/wwwroot/shop-location.html`（高德 JS），通过 `eshop-location://select?lat=...&lng=...` 回传坐标。key、页面托管、双向通信这套已跑通。

## 一、Android：店铺气泡

- 用 AMap `Marker` 的 `InfoWindowAdapter` 自定义气泡布局；
- 气泡带**箭头**、锚定 Pin，位置由 SDK 计算，始终在地图上层；
- 内容：封面、店名、距离、评分、营业、“主营产品”、“关闭”；
- 点按钮通过 bridge 回调 `MapViewModel`；
- 拖动/缩放跟随；点地图空白关闭。

回退：若原生 InfoWindow 放不下控件，用 MAUI 覆盖层 + `Projection.ToScreenLocation`，但必须在 Xiaomi 2411DRN47C 真机验证不被地图盖住；不行回原生。

## 二、Windows：WebView2 + 高德 JS 地图

### 页面

- 新增 `PlatformAdmin.API/wwwroot/map.html`（或复用 `shop-location.html` 扩展）；
- 用高德 JS API 2.0：地图、Marker、`InfoWindow`（带箭头）；
- 页面由平台域名提供，复用现有 JS key/域名白名单配置；
- **不缓存瓦片、不代理瓦片**。

### 通信

- MAUI → JS：`EvaluateJavaScriptAsync("window.eshopSetShops([...])")` 下发店铺；
- JS → MAUI：Pin 点击走 `eshop-map://pin?shopId=...`，MAUI `WebView.Navigating` 拦截；或 `postMessage`；
- 选中店铺后，JS 显示 `InfoWindow` 气泡；MAUI 同步 `SelectedShop`。

### 卡片与小窗

- Windows 的卡片/小窗**放在 HTML 内**（AMap `InfoWindow` + 右侧 HTML 面板），避免 WebView 与 MAUI 覆盖层的层级问题；
- 小窗只放主图 + 名称；点商品 → `eshop-map://product?shopId=...&productId=...`，MAUI 导航 `Catalog`；
- 样式与 Android 卡片保持一致（颜色/圆角/字号）。

### 回退

- 如果 WebView2 的 key/域名被拒，或 JS 地图在 Windows 上不可用：保留现有列表卡片（无箭头），并在卡上标注“Windows 地图待开通”。

## 三、侧滑小窗（两端一致）

- “主营产品” → 当前页右侧滑出，不跳页；
- 每项只显示：**商品主图 + 名称**；无价格、无按钮、无加购；
- 点任意商品 → `Catalog?shopId=...&productId=...`，所有操作在 Catalog；
- 关闭回气泡/卡片；点地图空白气泡和小窗一起关；
- 空/失败只显示一行状态。

## 四、代码范围

- Android：`AmapMapHandler`/`NativeMap` 的 InfoWindowAdapter、Pin 选中、气泡开关；
- Windows：`MapView` 的 WebView2 宿主、`map.html`、JS bridge；
- `MapViewModel.Featured.cs`：`OpenFeaturedProductCommand` 改导航 `Catalog`，不再进 `ShopWorkspace`；
- `FeaturedProductRow`：去掉 `PriceLabel`（或保留不显示）；
- 测试：气泡锚点、开小窗不跳页、窗内只有图+名、点商品进 Catalog、关闭/空白、Windows JS 地图。

## 五、不做

- 不在小窗里加购/改价/看详情；
- 不新建店铺主页；
- 不改 B6b 的 Catalog 店铺模式；
- 不缓存/代理高德瓦片；
- 不改高德 SDK 版本。

## 六、验收

### Android

- [ ] 点 Pin 出现带箭头的气泡，箭头指向该店，气泡在地图上层。
- [ ] 拖动/缩放，气泡跟随，不漂移。
- [ ] 气泡内容完整；点“主营产品”在当前页开右滑窗，不跳 CATALOG。
- [ ] 小窗只有主图 + 名称；点商品进 `Catalog?shopId=...&productId=...`。
- [ ] 关闭回气泡；点地图空白全关。

### Windows

- [ ] WebView2 能加载 `map.html`，高德 JS 地图正常显示（key/域名不被拒）。
- [ ] 店铺 Pin 正确；点 Pin 出现带箭头气泡。
- [ ] “主营产品”开右侧 HTML 小窗，只有主图 + 名称。
- [ ] 点商品导航 `Catalog?shopId=...&productId=...`。
- [ ] 关闭/空白行为一致。

### 通用

- [ ] 真机（Xiaomi 2411DRN47C）与 Windows 各附截图。
- [ ] 构建 0 错误、0 警告。
- [ ] 不缓存/代理高德瓦片。

## 七、说明

B6a 原卡的“固定行 + 下方抽屉 + ShopWorkspace”口径作废，以本卡为准；B6b 负责 Catalog 店铺模式的标头、返回和商品焦点。Windows WebView 方案依赖现有 `shop-location.html` 的 key/域名配置，若 key 不支持该来源，先回退列表并单开卡处理。
