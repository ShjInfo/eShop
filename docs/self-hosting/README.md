# 自有主机 PostgreSQL 通用装修安装包 2.1

平台数据库继续使用原有 SQL Server。自有主机包使用独立 ShopHost.Runtime 服务和 Npgsql，不改变 ShopAdmin.API、平台托管店铺及其 SQL Server 数据库。

店主在“我的申请”分别下载通用 Windows x64 安装包和领取本店配置文件。通用包不包含店铺身份或代理凭据，平台按内容标识生成并缓存一份，所有店铺共享；客户端也会验证 SHA256 并复用本机缓存。包含 PostgreSQL 18.6、分店服务、代理客户端、安装入口和缺失时使用的微软 VC++ 运行库组件。无需预装数据库、sqlcmd 或 .NET。完整解压后运行 Install.cmd，选择单独领取的本店配置文件；配置文件可放在任意用户选定目录。也可通过 -ConfigurationFile 参数传入。缺少 VC++ 组件时 Windows 可能要求管理员授权。初始化完成后可删除解压目录；实际程序已复制到持久化目录的 releases 中。

## 数据与升级

默认持久化目录为当前用户 LocalAppData/eShop/shops/ShopInstanceKey。其 postgres/data、storage、backups、local.json 独立于下载和程序版本目录。PostgreSQL 只监听 127.0.0.1，采用随机密码与 SCRAM，私有目录 ACL 限制安装用户和 SYSTEM。

同一店铺重装和同主版本升级会保留数据及数据库密码，先生成 pg_dump 自定义格式备份，再在事务内核验身份及数据库版本。版本超前、未知结构、错误店主或店铺会停止，不删除数据、不替换有效配置。PostgreSQL 跨主版本升级必须另行迁移，不能用新主版本 initdb 覆盖旧数据。首次安装中断会保留恢复凭据供同店重试。


安装后的登录启动任务启动 PostgreSQL、分店服务和代理；升级通过进程锁和停止请求与运行进程协调。仍需保持当前用户会话，注销或关机后平台显示离线。故障日志在持久化 postgres.log、agent-error.log 和安装目录 install-error.log。

## 代理与权限

仅对应申请人可下载，且申请须已通过、店主授权完成、店铺未停用。随机凭据只绑定一个店铺及安装代次，平台仅保存其 SHA256。重新领取本店配置会使旧代理凭据失效，但不轮换或删除本机 PostgreSQL 数据；重复下载通用包不影响店铺凭据或在线状态。

主机主动向平台发起 HTTPS 长轮询，不使用申请中填写的外部网址，也无需公网 IP 或入站端口。平台经代理调用 /api/shop，核对 GlobalShopId 和 ShopInstanceKey 后才显示 Online。不能仅凭安装器上报 Online。90 秒无有效心跳显示离线。代理只转发本店受限 API 和方法，平台停用时拒绝代理鉴权及新业务请求。

## 后置配置

8080 公网统一入口、身份签发地址、穿透 HTTPS 设置与检查顺序见 [统一入口联调](gateway-debugging.md)。

PlatformAdmin.API 的 SelfHosting:PublicUrl、SelfHosting:IdentityUrl 分别配置外部可达 HTTPS 平台和身份服务地址；空值沿用 ShopProvisioning:PlatformBaseUrl 和 Identity:Url。当前 localhost 仅供平台本机联调。SelfHosting:BundleRoot 默认是程序目录下 selfhosting/postgres-win-x64-v2.1.0。身份服务 issuer 和客户端信任证书也需与正式地址一致。

构建：powershell -File docs/self-hosting/Build-InstallationBundle.ps1，可传 -OutputPath。脚本从官方渠道获取依赖、验证固定 PostgreSQL ZIP 的 SHA256 和微软组件发布者签名，再发布自包含运行文件。通用 ZIP 仅收录发布文件、版本、内容标识和 SHA256 校验清单，不含 installation.json、平台连接或已安装店铺数据。本店配置为单独的私有 JSON 文件，绑定 PackageId 和版本，安装器拒绝错误匹配。

公共接口 GET /api/shop-installation/releases/current 查询最新发布；GET /api/shop-installation/releases/{id}/package 下载不可变公共 ZIP，支持 ETag、304、范围下载和长期缓存。SelfHosting:PackageCacheRoot 默认是程序目录下 selfhosting/package-cache，保留旧发布以便已有配置继续使用；服务重启后复用已有 ZIP。私有接口 POST /api/shop-applications/{id}/installation-config 只允许有效申请人领取，响应 no-store。旧逐店大包接口返回 410，提示更新客户端。

依赖来源：
- PostgreSQL 官方 Windows 二进制入口：https://www.postgresql.org/download/windows/
- EDB 官方二进制归档：https://www.enterprisedb.com/download-postgresql-binaries ，固定 18.6-5 Windows x64，SHA256 E2246BA91D22345BC3D017586C09EDE52D9DF180B1EEB480F050445F1CAD84E2。包中保留 server_license.txt 和 commandlinetools_3rd_party_licenses.txt。
- 微软 VC++ 组件：https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist/ ，构建和安装均核验签名。

## 验证

设置 ESHOP_SELFHOST_BUNDLE 为真实 PostgreSQL 包目录后执行 PlatformAdmin.UnitTests。真实进程测试在临时目录自动 initdb、建库、创建与修改商品及图片、重装和备份、主动接入平台代理，核对数据保留及错误身份拒绝。测试使用独立 SQL 平台库与独立嵌入式 PostgreSQL，结束后关闭进程并清理测试目录。
