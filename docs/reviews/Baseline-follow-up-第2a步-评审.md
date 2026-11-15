# Baseline follow-up 第 2a 步评审

- **结论：通过。33 个依赖文件已提交，干净检出 6 个错误、1 个警告，符合预期**
- 提交：`4131f89`（父 `14d139f`）
- 标题：`baseline/clientapp-deps`
- 评审时间：2026-11-15

---

## 一、提交核对

- `git show --stat` 共 33 个文件，与 verify worktree 的候选快照一致；
- 没有夹带地图/身份/导航的行为实现，也没有 AppHost/Catalog 或 C 类；
- 新 worktree `.codex/p1-verify-4131f89` 检出该提交，构建后仍干净。

## 二、构建结果

| 项 | 数值 |
|---|---|
| 错误 | **6** |
| 警告 | 1（WMC1509） |
| 上一轮 | 70 |

依赖闭包这一步把 70 降到 6，方向正确。

## 三、剩余 6 个错误

| 代码 | 位置 | 缺失 |
|---|---|---|
| CS1061 | `ShopRegistrationService.cs:480` | `IIdentityService.RefreshSessionAsync` |
| CS0117 | `MapView.xaml.cs:28,30,31,64` | `MapViewModel.IsLoading/HasError/Error/NearbyShops` |
| CS0103 | `ShopWorkspaceView.xaml.cs:40` | `AdminNavigationHost` |

这三组都要改行为，不属于依赖提交。

## 四、结论与下一步

**baseline 依赖部分到此为止**；HEAD 仍不可发布，但缺口已经收敛到三块功能：

1. `P1-B5a · 地图附近查询状态`：四个属性 + 查询/定位/刷新流程；
2. `P1-B5b · 身份会话续签`：`RefreshSessionAsync` 接口与实现；
3. `P1-B5c · 管理导航宿主`：`AdminNavigationHost` 及其依赖。

每张卡走正常验收，做完 Windows 应为 0 错误。不要把它们塞回 baseline。
