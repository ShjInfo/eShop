# P1-B5b 评审记录 · 身份会话续签（第一次）

- **结论：未通过。5 个文件已提交，但构建从 2 回退到 12，测试未跑**
- 提交：`1640849`（父 `9607102`）
- 标题：`P1-B5b 补齐身份会话续签`
- 评审时间：2026-11-15

---

## 一、提交边界

5 个文件，与卡一致：

- `Models/Token/AccountCredentials.cs`
- `Services/Identity/IIdentityService.cs`
- `Services/Identity/IdentityMockService.cs`
- `Services/Identity/IdentityService.cs`
- `tests/ClientApp.UnitTests/Services/IdentitySessionTests.cs`

## 二、构建结果

| 项 | 之前 | 现在 |
|---|---:|---:|
| 错误 | 2 | **12** |
| 警告 | 1 | 1 |

**回退了 10 个错误。**

12 个 CS0246 全部指向 5 个类型：

- `ContactCodeRequest`
- `ContactCodeResult`
- `VerifyContactCode`
- `ContactVerificationResult`
- `CompleteContactRecovery`

这些类型都在未跟踪的 `src/ClientApp/Models/User/ContactRecovery.cs` 里。

## 三、根因

`IIdentityService.cs` / `IdentityService.cs` 不只有 `RefreshSessionAsync`，还带着**联系信息验证码与账户恢复**的接口/实现。卡里只圈了 5 个文件，漏了它们依赖的 `ContactRecovery.cs`。

提交本身没混卡，是**范围划小了**。

## 四、修复

补一个跟进提交：

- 只提交 `src/ClientApp/Models/User/ContactRecovery.cs`；
- 提交信息 `P1-B5b 补联系信息模型`；
- 干净 worktree 重建，确认 **12 → 1**（只剩 `AdminNavigationHost`）；
- 再用独立 MSTest 跑 `IdentitySessionTests`：过期续签、失败回退 guest、并发串行。

完成后 B5b 才算通过。

## 五、结论

B5b 第一次提交**不可用**，HEAD 现在是 12 个错误，比 B5a 后的 2 个更差。先补 `ContactRecovery.cs`，把错误压回 1，再谈测试与关单。

---

## 六、第二次补提交（`a7b8823`）

- 只提交 `Models/User/ContactRecovery.cs`，1 个文件，父 `1640849`。
- 12 个 CS0246 **消失**，但错误数仍是 **12**：变成 11 个 CS1061 + 1 个 CS0103。

### 新的 11 个 CS1061

`EShopJsonSerializerContext` 缺 10 个生成成员（`ContactCodeResult` 报两次）：

`AccountLoginRequest`、`AccountRefreshRequest`、`BindingCodeRequest`、`CompleteContactRecovery`、`CompleteCustomerPasswordReset`、`ContactCodeRequest`、`ContactCodeResult`、`ContactVerificationResult`、`CustomerPasswordRecoveryResult`、`VerifyContactCode`。

`EShopJsonSerializerContext.cs` 在主工作区**仍是修改状态**，包含这些 `[JsonSerializable]`，但没提交；所以源生成器没生成对应成员。

### 结论

ContactRecovery 只解决了“类型找不到”，序列化注册还差一步。测试仍未跑。

**下一步**：提交 `src/ClientApp/Services/EShopJsonSerializerContext.cs` 的注册改动，重建确认 **12 → 1**，再跑 `IdentitySessionTests`。

---

## 七、第三次补提交（`11c1b28`）

- 只提交 `EShopJsonSerializerContext.cs` 的 10 条 `[JsonSerializable]`，1 个文件，父 `a7b8823`。
- Windows 构建 **12 → 1**：只剩 `ShopWorkspaceView.xaml.cs:40` 的 `AdminNavigationHost`（CS0103），另有 1 个 WMC1509 警告。
- `IdentitySessionTests`：**15 通过、0 失败、0 跳过**。过期令牌先续签并保留轮换凭据、无效续签凭据回退 guest、并发请求只同步一次，三项均通过。

### B5b 总账

| commit | 内容 | 文件 |
|---|---|---:|
| `1640849` | 身份会话续签 | 5 |
| `a7b8823` | 补联系信息模型 | 1 |
| `11c1b28` | 补序列化注册 | 1 |

合计 **7 个文件、3 个 commit**。原卡只圈了 5 个文件，最终 7 个是构建逼出来的必要闭包。

### 结论

**B5b 通过。** HEAD 只剩 `AdminNavigationHost` 1 个错误，可以进 B5c。手工“等 token 过期再发请求”的冒烟可留到 B5c 后与地图三态一起做。
