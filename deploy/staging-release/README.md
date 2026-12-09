# Release-aligned Staging lane

独立于现有 pilot Staging 的一套 release 对齐环境，用于验证 `prod-2026.12.06` 代码，不覆盖当前预发布数据。

## 端口

```text
HTTPS ingress : 172.25.66.160:8444
Basket gRPC   : 172.25.66.160:5222
MockPay       : 172.25.66.160:5681
```

## 镜像

全部从 `D:\eShop-Releases\prod-2026.12.06` 发布并构建：

```text
eshop-rel-identity.api:20261207
eshop-rel-platformadmin.api:20261207
eshop-rel-catalog.api:20261207
eshop-rel-webapp:20261207
eshop-rel-platformgateway:20261207
eshop-rel-shop.api:20261207
eshop-rel-basket.api:20261207
eshop-rel-ordering.api:20261207
```

MockPay 仍使用测试工具镜像 `eshop-wk19-mockpay:rc-android`，因为它带有测试专用的 bind/non-loopback 开关；它不是生产可发布组件。

### 生产候选镜像（GHCR）

生产镜像构建、推送和 stage 参数见 [image-registry.md](../../docs/development/image-registry.md)。

```bash
# 私有包先在 VM 登录一次（read:packages token）
printf '%s' "$GHCR_READ_TOKEN" | docker login ghcr.io -u <github-user> --password-stdin

docker compose \
  --env-file .env \
  --env-file release-images.env \
  pull
docker compose \
  --env-file .env \
  --env-file release-images.env \
  up -d --wait --wait-timeout 240
```

`release-images.env` 由 `deploy/build-images.sh` 生成，包含：

```text
IMAGE_PREFIX / IMAGE_TAG
MOCKPAY_IMAGE
ASPNETCORE_ENVIRONMENT=Production
PULL_POLICY=missing
```

模板见 `images.env.example`；不要提交 Registry 凭据。

**Stage 环境例外**：release-images.env 由 CI 生成时是 `ASPNETCORE_ENVIRONMENT=Production`，但 stage 的 MockPay 是 `http://localhost:5681`，Production 校验会拒绝本地 HTTP 支付网关，导致 platform 启动失败。Stage 部署时把该行改为：

```text
ASPNETCORE_ENVIRONMENT=Staging
```

生产环境必须使用真实 HTTPS 支付网关，不能沿用这个例外。

## 启动

```bash
cd /home/wk19ops/release-staging
# 首次需要创建 .env、tls、attachment-store
docker compose --env-file .env up -d --wait --wait-timeout 240
```

首次初始化：

```bash
printf 'DB_PASSWORD=%s\nBUS_PASSWORD=%s\nIDENTITY_SECRET=%s\nPAYMENT_SECRET=%s\nPREPROD_IP=172.25.66.160\nATTACHMENT_CERT=%s\n' \
  "$(openssl rand -hex 24)" "$(openssl rand -hex 24)" "$(openssl rand -hex 32)" "$(openssl rand -hex 32)" \
  "$(cat attachment-store/thumbprint)" > .env
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj '/CN=localhost' \
  -addext 'subjectAltName=DNS:localhost,IP:172.25.66.160' \
  -keyout tls/server.key -out tls/server.crt
```

`attachment-store` 需要从现有预发布复制测试附件证书；不能把生产私钥放进仓库或测试目录。

## 已验证

```text
gateway/health                              200
identity/.well-known/openid-configuration   200
platform-admin-api/health                   200
identity login (release seed bob)           200
/api/shops/directory (带 token)              200，空列表
```

## 当前限制

- 新 lane 已有 20 个 pilot 账号、`Release Staging Shop`、G01 商品和 1 笔已支付订单；没有小区配置，首页会显示“平台小区未配置”。
- 店铺 schema 100、`ShopInstance`、`dbo.Shop`/`dbo.ShopApplication` 已初始化，inventory/write mode 已开启。
- 未接入真实支付、真实域名/证书、短信/邮件/推送。
- 未做宿主端口代理和手机 APK 接入；目前只做服务级 smoke。
- 这只是 release 对齐 lane，不等于生产发布验收。

## 下一步

1. 在新 lane 初始化 `ShopHost` schema 和 pilot 数据。
2. 建独立 Android 测试包指向 `8444/5222/5681`。
3. 跑登录/商汇/购物车/结算/MockPay/订单。
4. 再做真实支付沙箱、公网测试域名、多店和异机恢复。

## 测试受信任证书

release lane 使用私有测试 CA，而不是把任意自签名证书加入系统信任：

```text
CA: CN=localhost, CA:TRUE
服务器证书: CN=localhost
SAN: DNS:localhost, IP:172.25.66.160
```

生成：`deploy/staging-release/make-test-ca.sh`  
CA 公钥、服务器证书和私钥只放在 VM 的 `tls/`，不提交仓库。

### Windows

已把测试 CA 安装到当前用户 Root（公钥指纹见运行记录），可用：

```powershell
certutil -user -addstore Root .\eShop-Staging-Test-CA.crt
curl.exe https://172.25.66.160:8444/gateway/health
```

### Android 手机

1. 把 `eShop-Staging-Test-CA.crt` 放到手机 `Download`；
2. 设置 → 安全 → 加密与凭据 → 安装证书 → CA 证书；
3. 选择该文件并确认。

Chrome 等系统浏览器会信任；应用 Debug 包本身通过测试证书回调访问，不依赖用户 CA。Release 版绝不加入 `user` CA 信任。

## 安全边界

- 测试 CA/私钥只用于 Staging；
- 生产必须使用正式域名和公开 CA；
- 不在 Release 的 `network_security_config.xml` 中加入 `<certificates src="user" />`。
