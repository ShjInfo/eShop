# 公网部署

## 移动端接入

| 入口 | 公网地址 | 云端转发 |
| --- | --- | --- |
| 平台网关与登录 | `https://jieshanghui.cn`，OIDC 路径 `/identity` | Nginx → frps 回环 8080 → PlatformGateway |
| 移动 BFF | `https://m.jieshanghui.cn` | Nginx → frps 回环 11632 → mobile-bff |
| 购物车 gRPC | `https://grpc.jieshanghui.cn` | Nginx HTTP/2 → `grpc_pass` 到 frps 回环 5221 → Basket.API（h2c） |

移动 BFF 提供 HTTP API。购物车用独立域名在同一台 Nginx 的 443 上提供 gRPC，证书须匹配该域名，客户端通过 ALPN 协商 HTTP/2。Nginx 到购物车的隧道传递明文 HTTP/2，需将 frps 的代理监听限定为云端回环地址。

### 开发机与客户端

- AppHost 配置使用 `PlatformGateway__PublicUrl=https://jieshanghui.cn` 及 `MobileBff__PublicHost=m.jieshanghui.cn`，也可在 AppHost 配置文件使用对应的节。删除原启动脚本中的全局 `AllowedHosts`。AppHost 将回环地址、平台域名和已配置的移动域名注入平台网关资源。
- Release 客户端默认使用上表三项。构建时可通过环境变量或 MSBuild 属性 `EshopApiBase`、`EshopIdentityBase`、`EshopBasketBase` 修改，身份基址须保留实际登录前缀。应用设置里填写的有效地址优先，测试默认值时使用干净安装或清除本应用的自定义端点。Debug 使用本机端口，Android 模拟器通过 `10.0.2.2` 访问宿主。
- Identity 的 MAUI 客户端注册通过 `MauiCallback` 配置回调，默认 `maui://authcallback`。登录须在实际 Release 安装包上验证浏览器跳回。Windows 回环回调仍由应用和 Identity 的既有配置处理。

### 部署与换机

1. 在云服务器为 `m.jieshanghui.cn` 与 `grpc.jieshanghui.cn` 配置 DNS，并放行供 ACME 验证的 80、HTTPS 的 443 和供 frpc 连接的 7000。将 frps 的 `proxyBindAddr` 配成 `127.0.0.1`，批准三个代理端口 8080、11632、5221，并保留现有认证。调整全局代理监听前，核对同一 frps 上其他代理的使用方。
2. 在开发机把 `deploy/frpc.toml.template` 作为 frpc 配置，给 frpc 进程提供 `ESHOP_FRPS_HOST` 和 `ESHOP_FRP_TOKEN`，或把所需段合并到现有配置。已存在的同端口代理请沿用原名称和访问设置。确认开发机三个服务端口以及云端回环转发均已监听，再按变更流程重载服务。
3. 在云机确保 Nginx 已运行并启用 SSL、HTTP/2 和 gRPC 模块，且包含 `/etc/nginx/conf.d/*.conf`。安装 Certbot，复制 `deploy/` 后运行 `sudo env ACME_EMAIL=ops@example.org bash deploy/setup-mobile.sh`。其他域名可通过 `MOBILE_HOST` 和 `GRPC_HOST` 指定。脚本先启用 HTTP-01，然后申请两个证书并启用 TLS。已有同名手工站点时，安排迁移窗口并备份、移除冲突的活动站点配置后再运行。平台网关原有站点继续由其既有配置管理。
4. 保持 Certbot 自动续期，并为续期后配置 Nginx reload，例如定期执行 `certbot renew --deploy-hook 'nginx -t && nginx -s reload'`。用 `certbot renew --dry-run` 检查续期。
5. 构建、签名并安装 Release 手机包，用可用账号验证商品列表和详情图片、系统浏览器登录回 App，以及购物车加购、改量和删除。商城购物车走 Basket.API，店铺自有购物车是另一条 HTTP 链路，不能替代 gRPC 验收。

### 排查顺序

1. 先验证 DNS、证书和平台 OIDC discovery 的 `issuer`。云端公网检查使用正常证书校验。网关对错误 Host 应返回 400。若公网错误 Host 返回 200，而开发机直连网关 8080 返回 400，检查云端默认站点是否接收了未知 Host，或是否把客户端 Host 改写为合法域名。
2. 商品列表用 `/catalog-api/api/catalog/items?api-version=1.0&PageSize=1`。从响应选取真实商品 ID，用 `/catalog-api/api/catalog/items/{id}/pic?api-version=2.0` 检查 `200` 和 `Content-Type: image/*`。
3. 400 时直连开发机目标服务，核对 Host 和实际 YARP 上游，确认启动器已移除全局 `AllowedHosts`。502 时从云端检查 frps 三条回环代理，随后检查开发机目标端口和 Nginx 错误日志。
4. 购物车返回 `Unavailable` 时检查公网证书、ALPN 的 `h2`、Nginx 的 `grpc_pass`、FRP 5221 和 Basket 的 HTTP/2 配置。若服务返回 `Unauthenticated`，检查 App 登录状态及 Basket 的令牌受众与身份服务配置。
