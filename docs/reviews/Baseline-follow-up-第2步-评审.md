# Baseline follow-up 第 2 步评审

- **结论：verify worktree 里错误从 70 降到 6，但没有提交；最后 6 个是功能代码，不是依赖文件**
- 主仓库 HEAD：`14d139f`（未变）
- verify worktree：`.codex/p1-verify-5637471`，HEAD `14d139f`，33 个候选路径未提交
- 评审时间：2026-11-15

---

## 一、分组结果

| 累计纳入 | 错误 | 日志 |
|---|---:|---|
| 第 1 步提交 | 70 | `p1-baseline-clientapp-14d139f/windows-build.log` |
| 三个共享契约链接 | 57 | `p1-baseline-deps/01-contracts.log` |
| 25 个接口/模型/分页 | **5** | `02-types.log` |
| 自托管共享契约 | 146（回升） | `03-selfhosting.log` |
| 84 条序列化/注册/消息类型 | 24 | `04-metadata.log` |
| 工作台操作客户端方法 | **6** | `05-operations.log` |

方向是对的：70 → 6。但中间自托管契约那一组把错误顶到 146，说明**依赖有环/有前置顺序**，不能一次性堆。

## 二、最后 6 个错误

| 数量 | 位置 | 缺失 | 性质 |
|---:|---|---|---|
| 1 | `ShopRegistrationService.cs:480` | `IIdentityService.RefreshSessionAsync` | 会话续签实现，不是声明 |
| 4 | `MapView.xaml.cs:28,30,31,64` | `MapViewModel.IsLoading/HasError/Error/NearbyShops` | 附近查询状态与流程 |
| 1 | `ShopWorkspaceView.xaml.cs:40` | `AdminNavigationHost` | 管理导航宿主及其依赖 |

这三组都要**改行为**才能补，不属于“编译依赖”：

- 补空的 `IsLoading/HasError/Error/NearbyShops` 会改变地图页行为；
- `RefreshSessionAsync` 涉及会话锁、强制同步、续签与回退；
- `AdminNavigationHost` 牵连采购、财务、帮助与多处管理路由。

Codex 停在这里、没提交，是对的。

## 三、问题：候选改动不在主仓库

33 个候选路径只在 verify worktree 里，主仓库 HEAD 仍是 `14d139f`、仍是 70 个错误。也就是说：

- 这轮成果**没有落到可提交的历史**；
- 如果 verify worktree 被清理，33 个候选就丢了；
- 主仓库的构建状态没有改善。

## 四、建议

分两段，不要把功能和依赖混在一个 commit：

### 第 2a 步 · 提交依赖闭包（可做）

- 把 verify worktree 的 33 个候选改动落到主仓库；
- 提交 `baseline/clientapp-deps`；
- 重建确认 **6 个错误**（不再要求 0）；
- 这一 commit 只含依赖文件与 csproj/序列化注册，不含地图/身份/导航的行为实现。

### 第 2b 步 · 最后 6 个错误（另开卡）

按功能拆三张卡，不要塞进 baseline：

1. `P1-B5a · 地图附近查询状态`：`MapViewModel` 四个属性 + 查询/定位/刷新流程；
2. `P1-B5b · 身份会话续签`：`RefreshSessionAsync` 接口与实现；
3. `P1-B5c · 管理导航宿主`：`AdminNavigationHost` 及其依赖。

每张卡走正常验收，不混进 baseline。

## 五、结论

第 2 步的**诊断**是成功的：70 → 6，且明确了最后 6 个是功能缺口。  
但**交付**没完成：没有 commit，主仓库没变化。先落 33 个依赖文件，再开三张功能卡，是干净的路径。
