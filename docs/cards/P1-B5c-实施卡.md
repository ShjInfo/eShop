# P1-B5c 实施卡 · 管理导航宿主

- **来源**：baseline follow-up 第 2 步剩余 6 个错误中的最后 1 个
- **前置**：`baseline/clientapp-deps`（`4131f89`）；建议先做 B5a、B5b
- **估算**：**2.5–3 人日（完整宿主）**，或 0.5 人日（临时 shim，见方案 B）
- **交付**：一个 commit + Windows 0 错误 + 管理导航走查截图

---

## 〇、现状

`ShopWorkspaceView.xaml.cs:40` 调 `AdminNavigationHost.WrapChild(this, section)`，HEAD 没有这个类型，报 CS0103。

`AdminNavigationHost` 不是一个小类，是管理端/店铺端的**导航宿主**：

- 侧栏、分组、展开状态、窄屏 overlay；
- 路由到 `PlatformShopList/Detail/Category`、`PlatformCustomer`、`PlatformActivity`、`PlatformLog`、`ShopFinance*`、`ShopPurchasing`、`HelpCenter`；
- 依赖 `AdminNavigationViewModel`、`ShopOperationsViewModel`、`AdminView`、多个 `Shop*ViewModel`、`CurrencyDisplayState`、`HelpContext`。

主工作区里这套文件基本都在，但**未跟踪**；相关闭包约 **50+ 个文件**。

---

## 一、方案 A（推荐）：完整宿主

### 范围内

- `Views/AdminNavigationHost.xaml(.cs)`
- `ViewModels/AdminNavigationViewModel.cs`
- 管理页：`PlatformShopList/Detail/Category`、`PlatformCustomer`、`PlatformActivity`、`PlatformLog`、`PlatformCustomerRole`、`ShopAgreementAdmin`
- 店铺页：`ShopOperationsView`、`ShopPurchasingView`、`ShopFinancePage` 及各 `ShopFinance*View`
- 帮助：`HelpCenterPage`、`HelpContext`
- 依赖：`ShopOperationsViewModel`、`ShopPurchasingInteraction`、`CurrencyDisplayState`、`AdminView` 改动、相关样式
- 测试：管理导航/路由的现有用例

### 验收

- [ ] `AdminNavigationHost` 的 CS0103 消失。
- [ ] Windows ClientApp **0 错误**（WMC1509 警告可保留）。
- [ ] 管理员登录后侧栏可用：分组展开、进入各管理页、返回。
- [ ] 店铺端 `?manage=true` 预览模式能包上侧栏。
- [ ] 窄屏 overlay 可开可关。
- [ ] commit 只含管理导航闭包，不夹带无关 C 类。

---

## 二、方案 B（临时）：no-op shim

只补一个最小 `AdminNavigationHost.WrapChild`，不包侧栏、不改路由：

```csharp
public static void WrapChild(ContentPage owner, string section, bool navigateCurrent = false)
{
    // TODO(B5c-full): 完整管理导航宿主未提交前，预览模式不包侧栏。
}
```

### 验收

- [ ] CS0103 消失，Windows 0 错误。
- [ ] 明确标注 TODO 与后续卡号。
- [ ] **不宣称**管理导航已完成；`?manage=true` 预览模式没有侧栏。

> 方案 B 只是让 HEAD 能构建，不是功能交付。选它就必须同时开一张 `B5c-full` 跟进卡。

---

## 三、不做

- 不新增管理功能；
- 不改 API；
- 不把 `Admin.AppHost` / `Catalog` 的迁移混进来。

---

## 四、建议

**优先方案 A**。这套宿主是管理端和店铺端的入口，用 no-op shim 会让 `?manage=true` 变成“没有侧栏的预览”，后续还是要补，等于把问题往后推。

如果时间盒只允许 0.5 天，选 B，但要在卡上写明“临时”，并保留跟进卡。
