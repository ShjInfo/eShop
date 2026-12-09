# 开发版、Stage 与生产镜像

> 工作编号：WK-20261209-04 · 2026-12-09
> 目标：生产拓扑未定时，先产出可晋级的生产候选镜像，用 stage 验证。

## 1. 三条 lane

| lane | 来源 | 环境 | 说明 |
| --- | --- | --- | --- |
| dev | 本机源码 / AppHost | `Development` | 日常开发；允许开发端点与 MockPay |
| stage | 私有 Registry 中的生产候选镜像 | `Production` + stage 数据库/证书 | 主要测试环境；验证生产配置 |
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
<registry>/<namespace>/eshop-prod-<suffix>:<release>
<registry>/<namespace>/eshop-stage-mockpay:<release>
```

例如：

```text
registry.example.com/eshop/eshop-prod-webapp:prod-20261209-01
registry.example.com/eshop/eshop-stage-mockpay:prod-20261209-01
```

## 3. CI 构建与推送

`release-artifact.yml` 的 `images` job 只在 **workflow_dispatch** 运行：

1. 下载同一 run 的 `eshop-server-publish`；
2. 解包 publish；
3. 登录私有 Registry；
4. `bash deploy/build-images.sh publish <release> <registry> --push`；
5. 上传 `release-images.env` 与 `release-images.tsv`（含逐镜像 digest）。

仓库 Secrets：

```text
REGISTRY             registry.example.com（只填主机名，不带 namespace）
REGISTRY_NAMESPACE   eshop（可选；为空则推到根 namespace）
REGISTRY_USERNAME    robot 账号
REGISTRY_PASSWORD    robot token
```

要求：

- Registry 必须 TLS；
- `REGISTRY` 是 Docker login 的主机名；namespace 单独用 `REGISTRY_NAMESPACE`，避免登录地址带路径；
- robot 账号只授予目标 namespace 的 push/pull；
- 保留至少 N-1 两个 release 的镜像；
- 生产部署按 digest 或不可变 release tag 拉取，禁止 `latest`。

## 4. 本地/VM 构建

```bash
bash deploy/build-images.sh <publish-dir> <release> <registry>[/<namespace>] [--push|--dry-run]
```

示例：

```bash
bash deploy/build-images.sh /srv/eShop/publish prod-20261209-01 \
  registry.example.com/eshop --push
```

输出：

```text
release-images.env
release-images.tsv
```

`release-images.env`：

```dotenv
IMAGE_PREFIX=registry.example.com/eshop/eshop-prod
IMAGE_TAG=prod-20261209-01
MOCKPAY_IMAGE=registry.example.com/eshop/eshop-stage-mockpay:prod-20261209-01
ASPNETCORE_ENVIRONMENT=Production
PULL_POLICY=missing
```

## 5. Stage 部署

在 `deploy/staging-release`：

```bash
docker login registry.example.com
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
- `PULL_POLICY=missing`：本机没有时从 Registry 拉取。

必须确认 stage 已关闭开发端点（`ESHOP_ENABLE_DEV_ENDPOINTS` 未开启）、使用 stage 自己的数据库和证书，不连接生产库。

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

## 8. 当前状态

- 构建脚本、CI job、stage Compose 参数化已完成；
- 尚未实际推送镜像：需要 Registry 地址、robot 凭据与命名空间；
- 30GB 华为云盘只建议做入口机，不承载 Registry 数据或生产数据库；
- 本次未改生产 `prod-2026.12.06`，也未部署 8444。
