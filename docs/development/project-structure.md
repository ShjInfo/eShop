# Shop 部署单元与依赖边界

> 工作编号：WK-20261209-02 · 2026-12-09
> 依据：`docs/reviews/WK-20261208-01-architecture-and-environment-review.md` §3.4、§8.4

## 1. 结论

Shop 相关代码已从“四个宿主各自复制 Shop.API 源码”收敛为：

```text
四个部署单元 ──> Shop.Core（共享实现）
                    ├─ Contracts
                    ├─ Presentation
                    ├─ Server
                    ├─ eShop.ServiceDefaults
                    └─ Shop.Backups
```

`Compile Include` 总数从 418 降到 **2**，只剩 Shop.API 自身的 `Program.cs` 与 `GlobalUsings.cs`。

## 2. 四个部署单元

| # | 单元 | 项目 | 入口 | 职责 |
| --- | --- | --- | --- | --- |
| 1 | 店铺 API 宿主 | `src/Shop.API` | `Program.cs` | 独立店铺 HTTP API；只保留宿主启动，实现全部在 Core |
| 2 | 平台管理宿主 | `src/PlatformAdmin.API` | `Program.cs` | 平台管理、托管店铺端点、平台财务/审核 |
| 3 | 托管店铺后台宿主 | `src/ShopAdmin.API` | `Program.cs` | 平台托管店铺的后台入口 |
| 4 | 自托管运行时 | `src/ShopHost.Runtime` | `Program.cs` | 自托管店铺安装、初始化、本地运行 |

`Shop.Core` 是共享库，不是部署单元；它不包含 `Program.cs`、不启动 HTTP 主机。

## 3. 依赖规则

- Contracts：不得引用任何项目；纯 DTO/枚举/契约。
- Presentation：只引用 Contracts；不得引用 Server/Core/Shop.API。
- Server：只引用 Contracts（当前还允许 `Presentation` 与 `eShop.ServiceDefaults`/`Shop.Backups` 等基础设施，见 §5 例外）。
- Shop.Core：只允许引用 Contracts、Presentation、Server、`eShop.ServiceDefaults`、`Shop.Backups`；不得引用四个 Shop 宿主。
- 四个 Shop 宿主：必须引用 Shop.Core；不得再出现 `Shop.API`/`ShopHost.Runtime` 的 `Compile Include` 源码复制。
- Shop.API：只允许编译 `Program.cs` 与 `GlobalUsings.cs`。

## 4. 护栏

```powershell
pwsh -NoProfile -File scripts/check-project-boundaries.ps1
```

检查内容：

1. 三类库引用方向；
2. Shop.Core 不得引用四个宿主；
3. PlatformAdmin/ShopAdmin/ShopHost 必须引用 Core，且不得复制 Shop 源码；
4. Shop.API 只允许 `Program.cs`/`GlobalUsings.cs`；
5. 统计剩余 `Compile Include`。

该步骤已接入 `.github/workflows/pr-validation.yml`，在构建前执行。

## 5. 已知例外与后续

- `Shop.Core` 目前引用 `Presentation`，原因是公开商汇目录需要 `ProductDisplay` 数据；后续应把该数据模型下沉到 Contracts，取消 Core→Presentation 依赖。
- `Amap.Maui` 仅 `net10.0-android`，`MapPrimitives` 已归 Presentation，`AmapExternalMapLauncher` 归 ClientApp；Android 平台绑定仍通过条件 ProjectReference。
- 四个部署单元尚未全部出现在当前 8444 Compose（平台宿主内嵌托管店铺端点），容器编排与生产晋级归 P2 后续工作。
- 本次只做源码结构拆分，未部署生产；生产 release 仍为 `prod-2026.12.06`。
