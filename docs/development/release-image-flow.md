# 生产候选镜像与 Stage 验证流程图

> 工作编号：WK-20261209-04 · 2026-12-09
> 对应 release：`prod-20261209-8`（run `48255480881`）

![生产候选镜像与 Stage 验证流程](images/release-image-stage-flow.png)

## 1. 流程说明

1. **本地修复 / 仓库**
   - 修复代码；
   - 推送到 fork 分支 `fix/clientapp-release-build`；
   - 质量门禁：`eShop.Server.slnf` Release 0 错误、边界脚本 PASS。

2. **GitHub Actions**
   - `publish`：18 个发布工程，产出 `eshop-server-publish` 与 SHA256 清单；
   - `images`：仅 `workflow_dispatch` 手动触发，构建 8 个生产候选镜像 + stage-only MockPay；
   - 认证：`GITHUB_TOKEN`，必要时用 `GHCR_TOKEN` PAT 兜底；
   - `GHCR_NAMESPACE` 必须是自己的 GitHub 用户名/组织，不能默认成上游。

3. **GHCR / 产物**
   - 镜像：`ghcr.io/shjinfo/eshop-prod-*:prod-20261209-8`；
   - MockPay：`ghcr.io/shjinfo/eshop-stage-mockpay:prod-20261209-8`；
   - artifact：`eshop-images-prod`，含 `release-images.env` 与逐镜像 digest 的 `release-images.tsv`。

4. **Stage VM**
   - `172.25.66.160:8444`；
   - `docker compose pull` + `up`；
   - Stage 因 MockPay 使用本地 HTTP，设置 `ASPNETCORE_ENVIRONMENT=Staging`；生产必须换真实 HTTPS 网关；
   - 验收：`shop-api` 稳定、无资源校验错误；customer-order / shop-pos / platform-finance 3/3 通过。

5. **Production（本次未执行）**
   - 生产主机、独立数据库、维护窗口尚未确定；
   - 晋级时使用**同一 digest**，只 pull、不 build；
   - 保留 N-1；生产环境使用 `Production` + 真实 HTTPS 支付网关。
   - 本次未改 `prod-2026.12.06`。

## 2. 失败回环

`publish` 或 `images` 失败时：

```text
失败日志 → 修代码 → 重新 push → 重新 Run workflow
```

典型问题：

| 现象 | 处理 |
| --- | --- |
| GHCR `denied` | 包级 Actions Write 或 `GHCR_TOKEN` |
| `Missing shop migration` | 资源校验必须指向 `ShopSchemaMigrator` 所在程序集 |
| stage 配置未生效 | VM 的 `compose.yml` 必须是参数化版本 |
| `Production` 拒绝 MockPay | stage 用 `Staging`；生产换 HTTPS 网关 |

## 3. 可编辑 Mermaid

```mermaid
flowchart TB
    subgraph DEV["① 开发 / 仓库"]
        A["本地修复<br/>Shop.API 资源校验"] --> B["推送 fork 分支<br/>fix/clientapp-release-build"]
        B --> Q["质量门禁<br/>Server.slnf 0 错误 · 边界 PASS"]
    end

    subgraph CI["② GitHub Actions"]
        C["publish<br/>18 个工程 + SHA256"] --> D["images<br/>workflow_dispatch"]
        D --> E["认证<br/>GITHUB_TOKEN / GHCR_TOKEN"]
    end

    subgraph REG["③ GHCR / 产物"]
        F["GHCR 私有包<br/>eshop-prod-*:prod-20261209-8"]
        G["Artifact<br/>release-images.env + tsv"]
    end

    subgraph STAGE["④ Stage VM"]
        H["compose pull + up<br/>172.25.66.160:8444"] --> I["Stage 配置<br/>Staging + MockPay"]
        I --> J["验收<br/>shop-api 稳定 · 3/3 e2e"]
    end

    subgraph PROD["⑤ Production（未执行）"]
        K["同一 digest 晋级<br/>Production + HTTPS 网关"]
    end

    B --> C
    D --> F
    D --> G
    F --> H
    G --> I
    J -.-> K
    D -.->|失败：修代码 / 重新 Run| A
```

## 4. 关键边界

- 镜像是环境无关的；`ASPNETCORE_ENVIRONMENT` 由部署时提供。
- Stage 与生产使用同一镜像 digest；生产禁止重新 build。
- `release-images.env` 是部署输入，不含凭据。
- 生产晋级仍需 `WK-20261209-03` 的拓扑、数据库与维护窗口确认。
