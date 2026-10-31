# 后台 Aspire 承载与选择性部署

`PlatformAdmin.API` 和 `ShopAdmin.API` 都是 `Microsoft.NET.Sdk.Web` 项目，可以单独发布为 ASP.NET Core Web API，也可以由 Aspire 承载。

`src/Admin.AppHost` 是后台专用的 Aspire AppHost。它不启动完整商城，只按配置启动平台后台、分店后台或两者。

## 部署模式

| 模式 | `AdminHosting__Mode` | 启动服务 | 使用数据库 |
| --- | --- | --- | --- |
| 分店客户机 | `shop` | `ShopAdmin.API` | 当前分店 `shopdb` |
| 平台客户机 | `platform` | `PlatformAdmin.API` | 平台 `platformdb` |
| 平台和分店共托管 | `combined` | 两个后台 API | 两个连接字符串 |

身份服务默认使用 `https://localhost:5243`。分店客户机通常应将 `AdminHosting__IdentityUrl` 指向平台统一身份服务，而不是在每个分店复制一套身份服务。

## 分店客户机

在分店客户机上配置当前分店自己的数据库和图片存储：

```powershell
$env:AdminHosting__Mode = "shop"
$env:AdminHosting__IdentityUrl = "https://identity.example.com"
$env:ConnectionStrings__shopdb = "Server=localhost;Database=wjzc_shop_0000000001;Trusted_Connection=True;Encrypt=False;TrustServerCertificate=True"
$env:AdminHosting__ShopStorageRoot = "D:\eShopData\shop-object-storage"

dotnet run --project .\src\Admin.AppHost\Admin.AppHost.csproj
```

每个分店只替换 `ConnectionStrings__shopdb` 和 `AdminHosting__ShopStorageRoot`，不需要修改代码。`ShopAdmin.API` 只读写该分店数据库和该分店的图片存储目录。

## 平台客户机

```powershell
$env:AdminHosting__Mode = "platform"
$env:AdminHosting__IdentityUrl = "https://identity.example.com"
$env:ConnectionStrings__platformdb = "Server=localhost;Database=wjzc;Trusted_Connection=True;Encrypt=False;TrustServerCertificate=True"

dotnet run --project .\src\Admin.AppHost\Admin.AppHost.csproj
```

平台客户机只启动 `PlatformAdmin.API`，不会启动任何分店管理服务。

## 平台与分店共托管

```powershell
$env:AdminHosting__Mode = "combined"
$env:AdminHosting__IdentityUrl = "https://identity.example.com"
$env:ConnectionStrings__platformdb = "Server=localhost;Database=wjzc;Trusted_Connection=True;Encrypt=False;TrustServerCertificate=True"
$env:ConnectionStrings__shopdb = "Server=localhost;Database=wjzc_shop_0000000001;Trusted_Connection=True;Encrypt=False;TrustServerCertificate=True"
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
