# 平台分店注册

`PlatformAdmin.API` 将分店注册分为两个阶段：先在平台库 `wjzc.dbo.Shop` 建立注册记录，再创建并初始化该分店的独立数据库。两个阶段分开可以让平台管理员重试失败的数据库初始化，而不会重复创建分店记录。

## 前置条件

1. 在目标平台数据库 `wjzc` 上执行一次 `docs/database/Prepare-Wjzc-ShopProvisioning.sql`。
2. SQL Server 登录账号必须能读写 `wjzc`、创建数据库、执行 `docs/database/Create-ShopDatabase.sql` 和 `docs/database/Seed-ShopDatabase.sql`。
3. 运行 API 的机器需要安装 `pwsh`、`sqlcmd` 和 `System.Drawing.Common` 所需的运行环境。
4. 请求身份的 JWT 必须申请 `platform-admin` scope（现有 `maui` 登录客户端允许申请，但不会自动申请），其 audience 必须为 `platform-admin`，并包含 `global_person_id`；对应的 Person 必须拥有启用的 `Administrators` 或 `PlatformAdministrators` 角色。
5. `ownerGlobalPersonId` 对应的 Person 必须已经拥有启用的 `ShopAdministrators` 角色。店主、地址、店铺分类和仓储记录必须预先存在。

默认配置位于 `src/PlatformAdmin.API/appsettings.json`：

```json
"ConnectionStrings": {
  "platformdb": "Server=localhost;Database=wjzc;Trusted_Connection=True;Encrypt=False;TrustServerCertificate=True"
},
"ShopProvisioning": {
  "PowerShellCommand": "pwsh",
  "ScriptPath": "../../docs/database/Provision-ShopDatabase.ps1",
  "Server": "localhost",
  "PlatformDatabaseName": "wjzc",
  "DatabasePrefix": "wjzc_shop",
  "PlatformBaseUrl": "https://platform.example.com"
}
```

示例中的 `PlatformBaseUrl` 必须替换为分店可访问的平台服务地址，不能使用店铺自己的 `url`；未配置时 provisioning 接口返回 `503`。生产环境应通过环境变量或部署配置覆盖连接字符串和 SQL Server 地址。`ScriptPath` 为相对路径时相对于 API 的 ContentRoot 解析，也可以配置绝对路径；发布目录中的 `database` 脚本可作为回退。

## 注册分店

```http
POST /api/platform/shops
Authorization: Bearer <platform-admin-token>
Content-Type: application/json
```

```json
{
  "name": "佳庭源分店",
  "ownerGlobalPersonId": "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
  "shopCategoryId": 1,
  "storageId": 1,
  "addressId": 1,
  "url": "jiatingyuan-shop-1",
  "sslEnabled": true,
  "secureUrl": "https://shop1.example.com",
  "hosts": "shop1.example.com",
  "shortDescription": "佳庭源分店",
  "fullDescription": "佳庭源分店说明"
}
```

成功返回 `201 Created`，并返回平台 Shop 的 `id`、`shopInstanceKey` 和 provisioning 状态。接口会在事务中检查店主角色、外键记录、平台 Store 和 URL 重复，然后插入 `dbo.Shop`。数据库名此时仍为空，避免把“平台注册成功”误认为“分店数据库已完成”。

## 创建分店数据库

```http
POST /api/platform/shops/{id}/provision
Authorization: Bearer <platform-admin-token>
```

接口返回 `202 Accepted`。服务端在后台调用 `Provision-ShopDatabase.ps1`，按以下规则生成数据库名：

```text
{DatabasePrefix}_{ShopId:D10}
例如：wjzc_shop_0000000012
```

同一 Shop 的并发请求由 SQL Server 会话锁互斥（包括跨 API 实例和服务重启）；锁已被其他进程持有时，新的脚本不会重复建库。PowerShell 退出码非零、启动失败或脚本异常都会把 `dbo.Shop.DatabaseProvisioningStatus` 设为 `3`；失败或服务中断后可再次调用 provisioning 接口，脚本会使用 `-Resume` 检查并继续已有数据库。若建库在建表中途失败，须先人工检查未完成的数据库，脚本不会覆盖或删除它。不要手工修改数据库名或把其他数据库绑定到该 Shop。

## 查询注册状态

```http
GET /api/platform/shops/{id}
Authorization: Bearer <platform-admin-token>
```

`databaseProvisioningStatus` 含义：

| 值 | 含义 |
| --- | --- |
| `0` | 尚未初始化 |
| `1` | 初始化中 |
| `2` | 已完成 |
| `3` | 初始化失败 |

只有状态为 `2` 且 `databaseName` 已写入时，分店 API 才应接收该分店的业务请求。

