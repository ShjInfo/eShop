# 开发版、Stage 与生产镜像（GHCR）

> 工作编号：WK-20261209-04 · 2026-12-09
> 目标：生产拓扑未定时，先产出可晋级的生产候选镜像，用 stage 验证。

## 1. 三条 lane

| lane | 来源 | 环境 | 说明 |
| --- | --- | --- | --- |
| dev | 本机源码 / AppHost | `Development` | 日常开发；允许开发端点与 MockPay |
| stage | GHCR 中的生产候选镜像 | `Production` + stage 数据库/证书 | 主要测试环境；验证生产配置 |
| prod | 与 stage **同一 digest** | `Production` | 生产主机确定后只 pull，不重建 |

不要构建“stage 专用镜像”和“生产专用镜像”两套内容。镜像只包含 Release 产物；环境差异由 Compose 环境变量提供。

## 2. 镜像集合

生产候选 8 个：

```text
webapp
identity.api
platformadmin.api
catalog.api
shop.api
basket.api
ordering.api
platformgateway
```

Stage 专用 1 个：

```text
mockpay
```

`ShopAdmin.API`、`ShopHost.Runtime` 暂不进平台 Compose，后续按四个部署单元单独出镜像。

命名：

```text
ghcr.io/<owner>/eshop-prod-<suffix>:<release>
ghcr.io/<owner>/eshop-stage-mockpay:<release>
```

例如：

```text
ghcr.io/example/eshop-prod-webapp:prod-20261209-01
ghcr.io/example/eshop-stage-mockpay:prod-20261209-01
```

GHCR 镜像路径必须小写；CI 会把 owner 自动转小写。

## 3. CI 构建与推送

`release-artifact.yml` 的 `images` job 只在 **workflow_dispatch** 运行：

1. 下载同一 run 的 `eshop-server-publish`；
2. 解包 publish；
3. 用 `GITHUB_TOKEN` 登录 `ghcr.io`；
4. `bash deploy/build-images.sh publish <release> ghcr.io/<owner> --push`；
5. 上传 `release-images.env` 与 `release-images.tsv`（含逐镜像 digest）。

workflow 权限：

```yaml
permissions:
  contents: read
  packages: write
```

不需要额外 Registry 密码，但必须在仓库 **Variables** 中设置：

```text
GHCR_NAMESPACE = 你的 GitHub 用户名或组织名（例如 example）
```

不要默认使用 `github.repository_owner`：当前 `origin` 指向上游 `dotnet/eShop`，默认值会把镜像推到 `dotnet` 命名空间。workflow 在变量为空时直接失败。

### 包写入被拒绝时

如果日志出现：

```text
Mounted from shjinfo/eshop-prod-webapp
error from registry: denied
```

说明构建成功，但 GHCR 拒绝写入。优先检查：

1. 仓库 `Settings → Actions → General → Workflow permissions` 设为 **Read and write permissions**；
2. 打开包设置：

   ```text
   https://github.com/users/ShjInfo/packages/container/eshop-prod-webapp/settings
   ```

   `Manage Actions access` 中把 `ShjInfo/eShop` 加为 **Write**；
3. 对全部 9 个包重复，或删除失败产生的包后重跑。

如果组织策略仍禁止 `GITHUB_TOKEN` 写包，可在仓库 Secrets 增加：

```text
GHCR_TOKEN = 经典 PAT，至少 write:packages + read:packages
```

workflow 会优先使用 `GHCR_TOKEN`，没有时回退 `GITHUB_TOKEN`。PAT 只用于 CI 推送，不要提交到仓库。

## 4. 本地/VM 构建

```bash
bash deploy/build-images.sh <publish-dir> <release> <registry>[/<namespace>] [--push|--dry-run]
```

示例：

```bash
bash deploy/build-images.sh /srv/eShop/publish prod-20261209-01 \
  ghcr.io/example --push
```

输出：

```text
release-images.env
release-images.tsv
```

`release-images.env`：

```dotenv
IMAGE_PREFIX=ghcr.io/example/eshop-prod
IMAGE_TAG=prod-20261209-01
MOCKPAY_IMAGE=ghcr.io/example/eshop-stage-mockpay:prod-20261209-01
ASPNETCORE_ENVIRONMENT=Production
PULL_POLICY=missing
```

## 5. Stage 部署

GHCR 私有包需要先在 stage VM 登录一次：

```bash
printf '%s' "$GHCR_READ_TOKEN" | \
  docker login ghcr.io -u <github-user> --password-stdin
```

`GHCR_READ_TOKEN` 使用带 `read:packages` 的 fine-grained PAT，保存在 VM 的受控环境/密钥存储，不写入仓库。

在 `deploy/staging-release`：

```bash
docker compose \
  --env-file .env \
  --env-file release-images.env \
  pull
docker compose \
  --env-file .env \
  --env-file release-images.env \
  up -d --wait --wait-timeout 240
```

Compose 读取：

- `IMAGE_PREFIX` / `IMAGE_TAG`：8 个生产候选镜像；
- `MOCKPAY_IMAGE`：stage 专用 MockPay；
- `ASPNETCORE_ENVIRONMENT=Production`：按生产配置运行；
- `PULL_POLICY=missing`：本机没有时从 GHCR 拉取。

必须确认 stage 已关闭开发端点（`ESHOP_ENABLE_DEV_ENDPOINTS` 未开启）、使用 stage 自己的数据库和证书，不连接生产库。

Stage 的 MockPay 使用 `http://localhost:5681`，`Production` 环境会按安全校验拒绝本地 HTTP 支付网关。Stage 部署时需把 `release-images.env` 的 `ASPNETCORE_ENVIRONMENT` 改为 `Staging`；生产必须使用真实 HTTPS 网关，不能沿用该例外。

## 6. 验收

部署后至少跑：

```powershell
node --test e2e-business/customer-order.spec.js
node --test e2e-business/shop-pos.spec.js
node --test e2e-business/platform-finance.spec.js
```

并核对：

- `/version.json` 的 release 与 `IMAGE_TAG` 一致；
- 8 个容器实际 image ID 与 `release-images.tsv` 的 digest 一致；
- MockPay 只在 stage 存在；
- 登录、店铺、POS、财务页面可用；
- 旧 release 镜像保留，可回退。

## 7. 生产晋级

生产主机确定后：

1. 选 stage 验证过的 `release` / digest；
2. 生产 Compose 使用同一 `IMAGE_PREFIX` + `IMAGE_TAG`；
3. 只 `pull`，不 `build`；
4. 保留 N-1；
5. 切换入口并冒烟，失败回退 N-1。

生产拉取建议使用只读 token，并按 digest 固定，不只依赖可变 tag。

## 8. 当前状态

- 构建脚本、CI job、stage Compose 参数化已完成；
- 尚未实际推送镜像：需要确认 GHCR owner/package 权限并手动运行 workflow；
- stage VM 拉取需要 `read:packages` 的只读 token；
- 30GB 华为云盘只建议做入口机，不承载 GHCR 缓存或生产数据库；
- 本次未改生产 `prod-2026.12.06`，也未部署 8444。
