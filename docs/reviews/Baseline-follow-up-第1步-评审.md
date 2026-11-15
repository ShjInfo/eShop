# Baseline follow-up 第 1 步评审

- **结论：边界干净、错误 112 → 70；但修正未完成，HEAD 仍不可构建**
- 提交：`14d139f`（父 `5637471`）
- 标题：`baseline: ClientApp 编译依赖与 D3b/D4 接线`
- 评审时间：2026-11-15

---

## 一、提交边界

12 个文件，与约定一致：

- `AppShell.xaml.cs`、`MauiProgram.cs`（只 D3b/D4 路由/DI hunk）
- `ClientApp.csproj`（音频包、四个共享契约链接、CS8632）
- `LocalBackendEndpoints.cs`
- `IShopApplicationLocationService.cs`、`IShopContext.cs`、`IShopSupplierService.cs`、`IStoreCommerceService.cs`
- `LocalMessageStore.cs`、`ShopRegistrationService.cs`
- `PlatformAdmin.UnitTests.csproj`、`ShopApplicationTests.cs`

没有混入条件依赖、AppHost/Catalog 或 C 类，边界合格。

## 二、构建结果

| 项 | 上一轮 | 本轮 |
|---|---|---|
| 错误 | 112 | **70** |
| 警告 | 1（WMC1509） | 1（WMC1509） |

减少 42 个，方向对，但仍差 70 个。

## 三、剩余错误

- CS0234：`eShop.Bundles`、`eShop.Coupons`、`eShop.CurrencyDisplay` 三个命名空间；
- CS0246：`ShopRegistrationService` 的依赖闭包，包括
  - 接口：`ICurrencySettingsService`、`ICustomerManagementService`、`ICustomerRoleService`、`IHostedShopService`、`INearbyShopService`、`IPlatformActivityService`、`IPlatformLogService`、`IProductTagService`、`IShopApplicationService`、`IShopCategoryManagementService`、`IShopInstallationService`、`IShopManagementService`、`IShopRegistrationService`、`IShopReviewOptionsService`；
  - 模型/分页：`ManagedShop`、`ManagedShopCategory`、`CustomerStatusChange`、`ShopApplication*`、`ShopProvisioningStart`、`NearbyShopPage`、`NearbySort`、`PlatformActivityPage`、`PlatformCustomerPage`、`PlatformLogPage`、`PlatformShopSummary`、`ProductTagPage`、`RegisterShopRequest` 等。

`ShopRegistrationService.cs` 已提交，但它引用的类型没提交，所以 HEAD 仍是“缺类型”的不可构建状态。

## 四、盘点分类需要修正

上一轮 A/B/C 把 `ManagedShop`、`ShopApplication*`、`NearbyShopPage`、`Platform*Page` 等放进 C 类“保留”，但构建日志证明它们是**必需依赖**。

下一步不能再按 A/B/C 表拍脑袋，要**以 70 个错误为准**逐项补。

## 五、下一步

`baseline/clientapp-deps`：

1. 按 70 个错误补接口、模型、分页类型与三个命名空间；
2. 每加一组就重建，直到 Windows 0 错误；
3. commit 后 `git show --stat` 自检；
4. 结果写入 `.codex/inbox/baseline-clientapp-deps.md`；
5. 不 push。
