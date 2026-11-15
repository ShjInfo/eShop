# P1-B5b 实施卡 · 身份会话续签

- **来源**：baseline follow-up 第 2 步剩余 6 个错误中的 1 个
- **前置**：`baseline/clientapp-deps`（`4131f89`）；建议先做 B5a
- **估算**：0.5 人日（实现已在主工作区，主要是收敛、测试与提交）
- **交付**：一个 commit + 测试日志 + 构建错误数对比

---

## 〇、现状

HEAD `4131f89` 的 `IIdentityService` 没有 `RefreshSessionAsync()`，`ShopRegistrationService.cs:480` 报 CS1061。

主工作区已有实现：

- `IIdentityService.cs` 已声明 `Task RefreshSessionAsync()`；
- `IdentityService.cs` 已有 `_sessionGate`、`GetAuthTokenCoreAsync(forceSync)`、`RenewAccessTokenAsync`、guest 回退；
- `IdentityMockService.cs` 有 no-op 实现；
- `AccountCredentials.cs` 已有 `AccountRefreshRequest`；
- `tests/ClientApp.UnitTests/Services/IdentitySessionTests.cs` 已有用例。

**不要重写**，只做收敛、验证、提交。

---

## 一、范围内

### 接口

`IIdentityService` 增加：

```csharp
Task RefreshSessionAsync();
```

### 实现（IdentityService）

- `_sessionGate` 串行化，避免并发续签；
- `RefreshSessionAsync` 调 `GetAuthTokenCoreAsync(forceSync: true)`，空结果抛 `HttpRequestException`；
- `GetAuthTokenCoreAsync`：
  - 无 token → 建会话；
  - 过期 → `RenewAccessTokenAsync`，失败 → guest；
  - 同步失败 → 再续签一次，仍失败 → guest；
- `RenewAccessTokenAsync` 支持 `eshop.rt.` 前缀走 `/api/identity/auth/refresh`，旧格式走 `/connect/token`；
- `IdentityMockService.RefreshSessionAsync` 为 no-op。

### 提交文件

- `src/ClientApp/Services/Identity/IIdentityService.cs`
- `src/ClientApp/Services/Identity/IdentityService.cs`
- `src/ClientApp/Services/Identity/IdentityMockService.cs`
- `src/ClientApp/Models/Token/AccountCredentials.cs`
- `tests/ClientApp.UnitTests/Services/IdentitySessionTests.cs`

---

## 二、不做

- 不改 Identity.API 服务端；
- 不新增登录/登出 UI；
- 不动 `ShopRegistrationService`（已提交）；
- 不混入 `AdminNavigationHost` 或其他页面。

---

## 三、验收清单

- [ ] `ShopRegistrationService.cs:480` 的 CS1061 消失。
- [ ] Windows 构建错误从 **2 降到 1**（只剩 `AdminNavigationHost`）。
- [ ] `IdentitySessionTests` 通过：过期续签、续签失败回退 guest、并发串行。
- [ ] 登录、登出、普通请求行为不变。
- [ ] commit 只含上述 5 个文件。

---

## 四、核验方式

- 构建日志对比 2 → 1；
- `IdentitySessionTests` 日志；
- 手工：登录后等 token 过期，发一次请求，确认自动续签或回退 guest。
