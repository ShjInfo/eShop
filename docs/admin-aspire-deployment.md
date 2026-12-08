# 后台 Aspire 承载与选择性部署

内置 `admin` 是平台系统管理员，使用独立平台人员记录，不复用客户或店主身份。身份服务启动时保证其管理员角色、注册身份和 `global_person_id` 关联；PlatformAdmin.API 启动时保证对应人员存在、有效、为系统账号并具备平台管理员角色。两端默认使用共享的保留人员标识。如已有正式管理员人员，可在两端设置相同的 `SystemAdministrator:PersonGuid`；发现不同关联或人员标识被其他账号占用时会停止并报错，不自动夺取他人的店铺身份。此规则不改变密码，也不影响专用密码重置工具。

身份服务与平台服务的 PlatformAdmin 策略同时要求已认证、`platform-admin` 授权范围及 `PlatformAdministrators` 角色；平台管理操作继续核验数据库内有效人员和角色。仅有授权范围的注册客户或店主不能进入平台管理接口。

`PlatformAdmin.API` 和 `ShopAdmin.API` 都是 `Microsoft.NET.Sdk.Web` 项目，可以单独发布为 ASP.NET Core Web API，也可以由 Aspire 承载。

`src/Admin.AppHost` 是后台专用的 Aspire AppHost。它不启动完整商城，只按配置启动平台后台、分店后台或两者。

## PostgreSQL 数据边界

后台运行时仅使用 PostgreSQL：`identitydb` 保存登录账号、角色和会话；`platformdb.dbo` 保存店铺登记、申请、草稿、协议、图片、私信和部署状态；`shopdb.dbo` 是迁移后的默认店铺运行库，新开通的平台托管店铺使用 `eshop_shop_{ShopId:D10}` 独立数据库。`dbo` 是 PostgreSQL schema 名，不表示访问 SQL Server。

本地 `eShop.AppHost` 的 PostgreSQL 使用固定数据卷。同机拆卷后（WK-20261208-08）：仓库编排默认使用开发独立卷 `eshop-dev-postgres-data`，不再默认指向生产卷；生产卷 `eshop-postgres-data` 由生产发布副本与启动脚本显式钉住（`Postgres:DataVolume` 配置或启动脚本环境变量），数据不迁移。仓库编排的本机密钥存储编号已换为开发专用（`9ac895bc-31eb-485a-b04b-f5e4b6f96ca3`），生产副本保留原编号（`b99dbce4-17d4-41d2-858a-2b0529d60bb8`），开发默认读不到生产卷/端口配置；`deploy/export-release.ps1` 导出时自动把副本编号恢复为生产存储。已有环境应先通过 `docker inspect` 确认当前 `/var/lib/postgresql/data` 对应的数据卷，再将该卷名设置到 AppHost 的用户机密 `Postgres:DataVolume`，继续使用已有数据库。仅设置 `ContainerLifetime.Persistent` 不足以保证容器被重新创建后复用原数据；切换已有环境时不要删除原数据卷或直接使用新的空卷。修改此配置后须重新构建并启动 AppHost 才会用于下一次容器创建。

完整 `eShop.AppHost` 注入 PostgreSQL 连接。单独运行 `Admin.AppHost` 或 API 必须显式提供 PostgreSQL 连接字符串；不再包含 SQL Server 回退。平台角色和店主的本地人员目录保留在 PostgreSQL 平台库中，登录账号及客户列表以身份服务为准，迁移不导入旧登录密码。平台运行账号需要平台库读写权限；开通新店还需 PostgreSQL `CREATEDB` 权限。若不向 API 授予建库权限，应由部署管理员预先创建对应空库。

独立店铺后台设置 `AdminHosting__PlatformBaseUrl`（直接运行 API 时为 `PlatformRegistry__Url`），用于实时核对平台停用状态；平台状态无法确认时不放行。完整 AppHost 和 combined 模式自动注入该地址。

## 部署模式

| 模式 | `AdminHosting__Mode` | 启动服务 | 使用数据库 |
| --- | --- | --- | --- |
| 分店客户机 | `shop` | `ShopAdmin.API` | 当前分店 `shopdb` |
| 平台客户机 | `platform` | `PlatformAdmin.API` | 平台 `platformdb` |
| 平台和分店共托管 | `combined` | 两个后台 API | 两个连接字符串 |

独立后台必须通过环境变量或用户秘密配置 `Identity:IntrospectionSecret`（也支持 `Parameters:identity-introspection-secret`），与身份服务保存的凭据一致。AppHost 将其作为 Aspire 秘密参数传递给两个后台 API；缺少配置时会在编排启动前报错，不自动生成一个与身份服务不匹配的秘密。不要将真实凭据写入配置文件或源码。

对于不应持有平台内部凭据的外部分店，可显式设置 `$env:Identity__UseLegacyAccountContext = "true"`，通过身份服务的 `/api/identity/auth/context` 验证当前账号与会话，此模式无需配置上述秘密。

身份服务默认使用 `https://localhost:5243`。分店客户机通常应将 `AdminHosting__IdentityUrl` 指向平台统一身份服务，而不是在每个分店复制一套身份服务。

## 分店客户机

在分店客户机上配置当前分店自己的数据库和图片存储：

```powershell
$env:AdminHosting__Mode = "shop"
$env:AdminHosting__IdentityUrl = "https://identity.example.com"
$env:Identity__IntrospectionSecret = "<与身份服务一致的令牌检查凭据>"
$env:ConnectionStrings__shopdb = "Host=localhost;Port=5432;Database=shopdb;Username=eshop;Password=<由部署环境提供>"
$env:AdminHosting__ShopStorageRoot = "D:\eShopData\shop-object-storage"

dotnet run --project .\src\Admin.AppHost\Admin.AppHost.csproj
```

每个分店只替换 `ConnectionStrings__shopdb` 和 `AdminHosting__ShopStorageRoot`，不需要修改代码。`ShopAdmin.API` 只读写该分店数据库和该分店的图片存储目录。

## 平台客户机

```powershell
$env:AdminHosting__Mode = "platform"
$env:AdminHosting__IdentityUrl = "https://identity.example.com"
$env:Identity__IntrospectionSecret = "<与身份服务一致的令牌检查凭据>"
$env:ConnectionStrings__platformdb = "Host=localhost;Port=5432;Database=platformdb;Username=eshop;Password=<由部署环境提供>"

dotnet run --project .\src\Admin.AppHost\Admin.AppHost.csproj
```

平台客户机只启动 `PlatformAdmin.API`，不会启动任何分店管理服务。

## 平台与分店共托管

```powershell
$env:AdminHosting__Mode = "combined"
$env:AdminHosting__IdentityUrl = "https://identity.example.com"
$env:Identity__IntrospectionSecret = "<与身份服务一致的令牌检查凭据>"
$env:ConnectionStrings__platformdb = "Host=localhost;Port=5432;Database=platformdb;Username=eshop;Password=<由部署环境提供>"
$env:ConnectionStrings__shopdb = "Host=localhost;Port=5432;Database=shopdb;Username=eshop;Password=<由部署环境提供>"
$env:AdminHosting__ShopStorageRoot = "D:\eShopData\shop-object-storage"

dotnet run --project .\src\Admin.AppHost\Admin.AppHost.csproj
```

该模式适合开发机、区域代理商或同时负责平台和一家分店的客户机。

## 生产发布

Aspire AppHost 是编排入口，不是替代两个 Web API 的业务进程。生产环境可以选择：

1. 继续运行 `Admin.AppHost`，由它在客户机上编排两个后台服务；
2. 分别发布两个 API，并由 Windows Service、IIS、容器平台或反向代理托管；
3. 使用 Aspire 的 manifest/publisher 生成部署清单，再将 API 和依赖资源部署到目标环境。

分别发布 API 的示例：

```powershell
dotnet publish .\src\PlatformAdmin.API\PlatformAdmin.API.csproj -c Release -o .\publish\platform-admin
dotnet publish .\src\ShopAdmin.API\ShopAdmin.API.csproj -c Release -o .\publish\shop-admin
```

发布后的进程仍通过以下环境变量选择数据库，不要把真实密码写入提交到 Git 的 `appsettings.json`：

```text
ConnectionStrings__platformdb
ConnectionStrings__shopdb
AdminHosting__IdentityUrl
ShopStorage__Root
```

## 端口和安全边界

Aspire 开发模式会为两个服务分配独立端口。生产环境应通过 IIS、Nginx、YARP 或云负载均衡器提供稳定 HTTPS 地址，并限制：

- `PlatformAdmin.API` 只能访问平台管理员；
- `ShopAdmin.API` 只能访问当前分店店主/店员；
- 分店数据库连接字符串只放在该分店的部署环境；
- 图片存储目录或对象存储桶按分店隔离。

## 从历史 SQL Server 一次性迁移

先暂停后台和店铺写入。导出工具与运行时分离，只读源库，不包含在 API 发布目录中。导出文件包含个人信息和附件，应存放在受控、忽略 Git 的本机目录。

```powershell
./tools/AdminPostgresMigration/Export-LegacyAdmin.ps1 -Database wjzc -OutputPath .codex/admin-postgres-export.json
# 安全配置 ADMIN_POSTGRES_CONNECTION，目标为 PostgreSQL platformdb
dotnet run --project tools/AdminPostgresMigration -- .codex/admin-postgres-export.json src/PlatformAdmin.API/Schema.sql

./tools/AdminPostgresMigration/Export-LegacyAdmin.ps1 -Database wjzc_shop_0000000001 -Scope Shop -OutputPath .codex/shop-postgres-export.json
# 将 ADMIN_POSTGRES_CONNECTION 的目标库改为 shopdb
dotnet run --project tools/AdminPostgresMigration -- .codex/shop-postgres-export.json src/ShopHost.Runtime/Schema.sql
```

导入在事务中完成，逐表核对行数并恢复自增序列；目标业务表已有数据时拒绝导入，不覆盖既有数据。二进制附件、商品和图片索引保留，SQL Server rowversion 转为 PostgreSQL bigint。平台人员表只迁移后台所需字段，不迁移旧密码；登录账号仍以 PostgreSQL 身份服务为准。图片文件仍在原对象存储目录，须继续配置同一 `ShopStorage__Root`。

如平台已启动并生成默认分类，但历史店铺分类漏导，可单独补导分类：

```powershell
./tools/AdminPostgresMigration/Export-LegacyAdmin.ps1 -Database wjzc -Scope ShopCategories -OutputPath .codex/shop-categories-export.json
# ADMIN_POSTGRES_CONNECTION 必须指向当前运行实例实际使用的 platformdb，可通过 aspire describe platform-admin-api 核对。
dotnet run --project tools/AdminPostgresMigration -- .codex/shop-categories-export.json src/PlatformAdmin.API/Schema.sql --shop-categories-only
```

该模式只插入缺失的 `ShopCategory.Id`，不修改其他表或已有分类；名称、父级、发布和删除状态均沿用源记录。默认分类与源分类编号相同时保留现有记录。导入在事务内完成，核对源分类编号是否全部存在并恢复自增序列，可重复执行。客户端返回后重新打开开店申请页即可重新加载分类，无需重启后台。

切换前在目标平台库将已迁移店铺的 `Shop.DatabaseName` 映射为真实 PostgreSQL 目标库，例如店铺 1 对应 `shopdb`；不能指向其他店铺的库。确认实例键、店主、行数和平台停用状态后再恢复后台。源库保留作归档，不删除、不回写，也不作为运行时失败回退数据源。旧数据库初始化脚本仅作历史参考。

测试通过 `ESHOP_TEST_PLATFORM_CONNECTION` 指定 PostgreSQL 测试服务器，创建唯一命名的隔离库；测试结束仅删除该隔离库。真实 Windows 自托管安装包测试另需 `ESHOP_SELFHOST_BUNDLE`。
