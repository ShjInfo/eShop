# P1-B5a 评审记录 · 地图附近查询状态

- **结论：代码与测试通过；Windows 三态截图等 B5c 后补**
- 提交：`9607102`（父 `4131f89`）
- 标题：`P1-B5a 补齐地图附近查询状态`
- 评审时间：2026-11-15

---

## 一、提交边界

3 个文件，与卡一致：

- `src/ClientApp/ViewModels/MapViewModel.cs`
- `src/ClientApp/Views/MapView.xaml.cs`
- `tests/ClientApp.UnitTests/ViewModels/MapViewModelTests.cs`

没有夹带其他页面或身份/导航改动。

## 二、构建

| 项 | 之前 | 现在 |
|---|---:|---:|
| 错误 | 6 | **2** |
| 警告 | 1 | 1 |

4 个地图相关 CS0117 全部消失；只剩：

- `ShopRegistrationService.cs:480` → `RefreshSessionAsync`（B5b）
- `ShopWorkspaceView.xaml.cs:40` → `AdminNavigationHost`（B5c）

## 三、测试

独立 MSTest 跑本次提交的原始测试与依赖：**10 通过、0 失败、0 跳过**。

覆盖：成功、空列表、异常后重试、旧请求取消不覆盖新结果、半径切换重新请求、排序复用已有数据、默认位置与交互。

一处与卡不同：卡写“排序后重新查询”，现有实现是**本地排序**，没有重新请求。本次保留该行为，已在结果中注明；不算错误，但如果后端排序与本地排序规则不一致，需要后续对齐。

## 四、待补

**Windows 三态截图未生成**：客户端仍因最后 2 个错误无法构建，加载/列表/错误三态和定位按钮手工点验做不了。

这不是 B5a 的代码问题，是编排顺序问题。等 B5b、B5c 做完、Windows 能构建后，补一次手工走查即可关单。

## 五、结论

B5a 的提交、构建收敛、单测都通过；**手工 UI 验收顺延到 B5c 之后**。下一步 B5b。
