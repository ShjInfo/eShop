# P1-B6a 实施卡 · 地图店铺卡与侧滑小窗

- **来源**：地图店铺交互
- **前置**：现有 `MapView`/`MapViewModel`
- **估算**：5.5 人日（含 Android 原生地图 z-order spike）
- **交付**：Android 地图可点 Pin 出卡片、侧滑小窗显示主营产品；Windows 列表等价

---

## 〇、现状

- `MapView.xaml` 是 `Grid` + `maps:Map` + Pin 模板；Android 由 `AmapMapHandler` 落到高德；
- `Pin_MarkerClicked` 现在直接 `pin.Location.OpenMapsAsync()`，要改成“选中店铺”；
- Windows 没有高德地图，当前是 `CollectionView` 列表；
- `Store`/`ShopDirectoryEntry` 有名称、距离、评分、营业、封面，没有主营产品。

## 一、范围内

### 选中与卡片

- 点 Pin → 找到对应 `Store`，设 `SelectedStore`，地图轻移居中；
- 底部浮出卡片：封面、店名、距离、评分、营业状态；
- 点地图空白/关闭 → 收起卡片；
- 外部导航移到卡片里的“导航”按钮（B6c），不再由 Pin 直接拉起。

### 侧滑小窗

- 卡片上“主营产品”/单项 → 右侧滑出小窗（`TranslationX` 动画或 BottomSheet）；
- 小窗最多 6 个在售商品：图、名、价；
- 点产品 → 店铺主页（B6b 路由，带 `shopId` + `productId`）；
- 小窗底部“进入店铺主页”；
- 空/失败显示“暂无推荐”。

### 数据

新增 `GET /api/shops/{id}/featured-products?limit=6`：

- 只返回在售、有图商品；
- 排序：推荐位/销量/更新时间；
- `Registered` 可读；按 shopId 缓存 60 秒。

### 平台差异

- Android：原生地图 + MAUI 覆盖层；**先做 z-order spike**，覆盖层被盖住就改为“地图上方固定卡片区”；
- Windows：列表选中 → 同样卡片/小窗，不要求地图 Pin。

### E1 遗留（随 B6a 收口）

- 429/402 后**停止自动重试**，只显示升级提示；
- 真机验证：地图拖动、页面可见性切换、CATALOG Tab 来回切换，不重复初始化。

## 二、不做

- 不做店铺主页改造（B6b）；
- 不做电话/微信/导航（B6c）；
- 不做 POS/职员入口（B7）；
- 不做自定义地图/瓦片代理。

## 三、验收

- [ ] Android 点 Pin 出卡片，地图居中；点空白收起。
- [ ] 卡片“主营产品”打开小窗，最多 6 个商品，图/名/价正确。
- [ ] 点产品进入店铺主页并带 `shopId`/`productId`。
- [ ] Windows 列表选中出同样卡片/小窗。
- [ ] 商品空/接口失败不阻塞卡片。
- [ ] 连续点 10 个 Pin 不重复创建页面、不泄漏事件。
- [ ] 429/402 后不自动重试，只提示升级（E1 遗留）。
- [ ] 真机地图拖动、可见性切换、CATALOG Tab 来回切换通过（E1 遗留）。
- [ ] Windows/Android 构建 0 错误、0 警告。
- [ ] 不改变现有附近列表/地图拖动行为。

## 四、风险

- 原生地图与 MAUI 覆盖层层级（最大风险，先 spike）；
- Pin 点击与地图拖动冲突；
- 小窗手势与地图手势冲突；
- 商品接口性能（按 shop 缓存 + limit）。
