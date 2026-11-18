# 店主机通过 8080 统一入口联调

## VS 本机 ClientApp 调试

在 VS 中运行 Windows Debug ClientApp 时，生成步骤会自动检查 Docker Desktop 和本仓库 eShop.AppHost，缺少时启动，并在身份服务、商品接口和平台网关就绪后才启动客户端。已运行的后端直接复用；重复调试不会重复启动后端；关闭客户端后保留后端。项目关闭了 Debug 快速跳过生成检查，因此每次 F5 都会执行准备步骤，即使程序代码没有修改。

默认仍连接 `https://localhost:5243` 身份服务和 `http://localhost:11632` 移动端网关，不需要改为公网域名，也不需要添加穿透请求头。自动准备仅用于 VS 中的 Windows Debug 构建；命令行普通构建、设计时构建、手机端和 Release 不触发。使用远程服务器或模拟数据时，可在 ClientApp.csproj.user 的 PropertyGroup 中设置 `<AutoStartLocalBackend>false</AutoStartLocalBackend>` 关闭。首次仍需安装 Docker Desktop、.NET SDK 和 Aspire CLI，并完成 Docker Desktop 首次设置。

启动进度显示在 VS“输出 → 生成”中，失败会终止本次启动；修正后再次按 F5 即可重试。日志在主仓库 `.codex/local-backend/startup.log`。默认等待后端最多 5 分钟，并通过跨进程锁协调多个启动检查。如果 Docker 启动后发现本仓库 AppHost 中关键服务已经失败，会自动重新启动一次该 AppHost；不会停止其他项目的 AppHost。也可手动运行 `powershell -NoProfile -ExecutionPolicy Bypass -File docs/development/Ensure-ClientBackend.ps1`。

检查 Aspire 中 postgres、identity-api、catalog-api、mobile-bff 均已就绪。如果 AppHost 是在 Docker 未启动时运行的，启动 Docker 后重新启动 AppHost。身份服务会等待身份数据库就绪后启动。平台网关的地图文件直接从构建输出 wwwroot 加载，Development 模式也不依赖不存在的源代码 wwwroot 目录。

在主仓库启动 `src/eShop.AppHost/eShop.AppHost.csproj`，会同时启动 PlatformGateway，监听 `http://127.0.0.1:8080`。内网穿透客户端应运行在同一电脑并映射到此端口；8080 不能再同时运行 `.tmp-serve.js`。原 map-mall 静态页面已复制到网关 wwwroot，根页面保留。

| 对外路径 | 目标服务 |
| --- | --- |
| `/api/...` | PlatformAdmin.API，包含安装包、领取配置及店主代理长轮询 |
| `/platform-admin-api/...` | 同一平台服务，移除此前缀，兼容客户端地址 |
| `/identity/...` | Identity.API，包含发现文档、密钥、登录、令牌、刷新、账号接口 |
| `/gateway/health` | 网关自身状态 |

AppHost 的 `PlatformGateway:PublicUrl` 当前为 `https://13094tn9456ii.vicp.fun`，要求 HTTPS、不含路径。修改此一项后重启 AppHost，会同步注入：

- 网关 `Gateway:PublicUrl`。
- Identity.API `Identity:PublicUrl` 为公网入口加 `/identity`。令牌签发和会话刷新使用同一个 issuer，公网发现文档的所有端点保留 `/identity`。
- PlatformAdmin.API `SelfHosting:PublicUrl` 和 `SelfHosting:IdentityUrl`。新领取的店铺配置自动使用上述地址。

平台内部的 `Identity:Url` 仍为 Aspire 的本机身份服务地址；验证令牌时读取该服务的发现文档和密钥，认可其中统一的公网 issuer，不依赖公网穿透的可用性。

## 内网穿透要求

必须在穿透服务商处开通此域名的 HTTPS 入口并配置可信证书，转发到 `127.0.0.1:8080`。HTTPS 终止于穿透服务时，需要将 `X-Forwarded-Proto: https` 转发给网关。网关只信任本机代理的转发信息。公网 HTTP 会跳转至 HTTPS；不要使用纯 HTTP 登录、领取配置或传输代理凭据。如果 HTTPS 返回 IIS 500，需要在穿透服务商处修复该 HTTPS 映射，本机项目无法替第三方入口安装证书。

网关默认只允许 localhost、本机回环地址和当前公网域名的 Host。更换域名时同步更新 PlatformGateway 的 AllowedHosts。长轮询可能等待约 25 秒，代理空闲超时应大于 60 秒。网关不缓存私有配置，不去除 Authorization、X-Shop-Agent-Key、Range 等请求头，保留下载和私有响应的缓存控制。

## 检查顺序

1. 平台电脑访问 `http://127.0.0.1:8080/gateway/health`，应返回 platform-gateway。
2. 访问 `http://127.0.0.1:8080/identity/.well-known/openid-configuration`，issuer 应为 `https://13094tn9456ii.vicp.fun/identity`，token_endpoint 和 jwks_uri 也应包含该域名及 `/identity`。
3. 从店主机访问 `https://13094tn9456ii.vicp.fun/gateway/health`、`/identity/.well-known/openid-configuration`、`/api/shop-installation/releases/current`，应正常返回，无证书错误和循环跳转。
4. 更新服务后重新登录或让客户端同步刷新令牌。旧本店配置不会自动改写；重新领取本店配置并重新运行安装入口，已有 PostgreSQL 数据保留，旧代理凭据失效。通用安装包不需重做。
5. 平台显示 Online 前会通过代理检查本店身份；只下载文件或上报“已初始化”不会直接变为在线。

可独立运行网关进行排查：`dotnet run --project src/PlatformGateway/PlatformGateway.csproj`。这时上游使用 appsettings.json 的本机默认端口；完整联调推荐 AppHost，由它注入实际服务地址。
