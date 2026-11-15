# P1-B5a 实施卡 · 地图附近查询状态

- **来源**：baseline follow-up 第 2 步剩余 6 个错误中的 4 个
- **前置**：`baseline/clientapp-deps`（`4131f89`）
- **估算**：0.5 人日（实现已在主工作区，主要是收敛、测试与提交）
- **交付**：一个 commit + 构建错误数对比 + 测试日志 + Windows 截图

---

## 〇、现状

HEAD `4131f89` 的 `MapViewModel` 缺 `NearbyShops / IsLoading / Error / HasError` 及查询流程，`MapView.xaml.cs` 第 28、30、31、64 行报 4 个 CS0117。

主工作区已有实现（`MapViewModel.cs`、`MapView.xaml.cs`、`MapViewModelTests.cs` 均为修改状态），**不要重写**，只做收敛、验证、提交。

---

## 一、范围内

### `MapViewModel`

- `IReadOnlyList<NearbyShop> NearbyShops`
- `bool IsLoading`
- `string? Error`
- `bool HasError => !string.IsNullOrWhiteSpace(Error)`
- `bool HasShops => NearbyShops.Count > 0`
- `LoadNearbyAsync`：取 `CurrentLocation / MapCenter / fallback` 为圆心，调 `INearbyShopService.GetNearbyAsync(lat, lng, RadiusMeters, null, SortMode, PageSize, 0, ct)`
- 取消：新的查询取消旧的 `_loadCts`；取消后不写 `Error`、不复位 `IsLoading`
- `LocateCurrentPositionCommand`

### `MapView.xaml.cs`（Windows）

- loading 标签绑定 `IsLoading`
- error 标签绑定 `HasError` / `Error`
- 列表绑定 `NearbyShops`
- 定位按钮绑定 `LocateCurrentPositionCommand`

### 测试

`MapViewModelTests` 覆盖：

- 成功：加载后 `NearbyShops` 有值、`IsLoading=false`、`HasError=false`
- 空列表：`HasShops=false`、无错误
- 异常：`Error` 有值、`HasError=true`
- 取消：旧查询不覆盖新查询结果
- 半径/排序切换后重新查询

---

## 二、不做

- 不新增 `INearbyShopService`，不接地图 SDK；
- 不动其他页面、不改 API；
- 不把身份续签、管理导航的改动混进来。

---

## 三、验收清单

- [ ] `MapView.xaml.cs` 的 4 个 CS0117 消失。
- [ ] Windows 构建错误从 **6 降到 2**（只剩 `RefreshSessionAsync`、`AdminNavigationHost`）。
- [ ] 测试：成功、空、异常、取消、半径/排序。
- [ ] Windows 手工：地图页显示“加载中→列表/空/错误”，定位按钮可用。
- [ ] 无其他页面回归。
- [ ] commit 只含 `MapViewModel.cs`、`MapView.xaml.cs`、`MapViewModelTests.cs`。

---

## 四、核验方式

- 构建日志对比 6 → 2；
- 测试日志；
- Windows 截图（加载、列表、错误三态）。
