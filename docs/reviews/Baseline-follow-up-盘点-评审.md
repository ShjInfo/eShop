# Baseline follow-up 盘点评审

- **结论：盘点可信，但不能照单全收；先提交 A 的 10 个已确认项 + B 的 2 个 hunk，重建后再迭代**
- 来源：`.codex/inbox/baseline-inventory.md`（92KB，620 行）
- 评审时间：2026-11-15

---

## 一、盘点数据

| 项 | 数值 |
|---|---|
| Windows ClientApp 构建 | 112 错误、1 警告 |
| `src/tests` 展开 | 421 条（133 修改、1 删除、287 未跟踪） |
| A 构建与底座 | 49 个路径 |
| B 卡片残留 | 2 个路径 |
| C 留在工作区 | 370 个路径 |

A 的 49 个里：

- 8 条由构建错误或已提交引用**确认**；
- 18 条条件依赖（`ShopRegistrationService` 的接口闭包，未编译验证）；
- 2 条测试底座（`PlatformAdmin.UnitTests.csproj`、`ShopApplicationTests.cs`）；
- 21 条 AppHost/Catalog 运行底座候选（与 Windows 构建无关）。

---

## 二、可信的地方

- 错误是真实的：CS0246 缺 `IShopContext`、`ILocalMessageStore`、`IShopSupplierService`、`IStoreCommerceService`、`ShopRegistrationService`；CS0234 缺共享契约链接；`Plugin.Maui.Audio`；CS8632；WMC1509。
- 确认项能对上：`ClientApp.csproj`、`LocalBackendEndpoints.cs`、`IShopApplicationLocationService.cs`、`IShopContext.cs`、`IShopSupplierService.cs`、`IStoreCommerceService.cs`、`LocalMessageStore.cs`、`ShopRegistrationService.cs`、测试项目与基类。
- B 类只挑 `AppShell.xaml.cs`、`MauiProgram.cs` 的路由/DI hunk，方向对。
- 建议分组（ClientApp 编译依赖 / D3b-D4 接线与测试底座 / AppHost-Catalog 底座）合理。

这次没有再编文件名。

---

## 三、不能照单全收

### R1 · A 里只有 10 条是“确认”的

49 条里 18 条条件依赖、21 条运行候选。把 49 条一起提交，会把 AppHost/Catalog 的未验证改动拖进来，违背“先让 Windows 构建通过”的目标。

**应先提交 10 条确认项 + B 的 hunk，重建；错误降下来后再按编译报错逐条加条件依赖。**

### R2 · C 里混着我们的交付文档

`docs/cards/`、`docs/reviews/`、`docs/clientapp-backlog.json`、`docs/ClientApp-改动清单.md` 都在 C 类“留在工作区”。这些是本轮交付物，应该单独一个 `docs` commit，不该一直未跟踪。

### R3 · 测试底座不补，已提交的测试跑不了

`PlatformAdmin.UnitTests.csproj` 和 `ShopApplicationTests.cs` 未跟踪，而 D3b/D4 的测试文件已提交并引用它们。干净检出里测试项目本身就不完整。

### R4 · 112 个错误说明 HEAD 不可发布

这不是“9 个文件”的小缺口，是 Windows 客户端在干净检出上根本编译不过。提交链必须补到 0 错误，才能谈发布。

---

## 四、建议的提交顺序

| 顺序 | commit | 内容 | 验收 |
|---|---|---|---|
| 1 | `baseline/clientapp-compile` | A 的 10 条确认项 + B 的 2 个 hunk（`git add -p`） | 干净检出 Windows 构建错误数明显下降 |
| 2 | `baseline/clientapp-deps` | 只加编译报错要求的条件依赖，逐条验证 | Windows 0 错误 |
| 3 | `baseline/apphost-catalog` | AppHost/Catalog 迁移与配套测试，先独立验证启动 | 平台 API/迁移可用；不作为 Windows 前置 |
| 4 | `docs/clientapp-backlog` | `docs/cards/`、`docs/reviews/`、`docs/clientapp-backlog.json`、`docs/ClientApp-改动清单.md` | 文档可追溯 |

每步之后重建；不 push。

---

## 五、结论

盘点本身通过，可以作为工作清单；但它不是“直接提交 49 条”的许可。**先 10 条确认项，再按编译错误迭代**，是唯一能把 112 个错误降到 0 的稳妥路径。
