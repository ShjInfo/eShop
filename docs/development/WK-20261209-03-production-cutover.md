# WK-20261209-03 生产迁出开发机与 Production 切换

> 状态：进行中（仅准备阶段；生产未改动）
> 依据：`docs/reviews/WK-20261208-01-architecture-and-environment-review.md` §8.4 P2
> 前置成果：`WK-20261209-04` 已产出并验证 `prod-20261209-8`

## 1. 目标

把生产从“开发机 + Aspire AppHost + 同卷 Postgres”迁到独立运行环境：

- 计算与开发机分离；
- 数据库独立实例/卷，不与开发共用；
- Docker Compose 运行，生产禁止 `dotnet build`；
- `ASPNETCORE_ENVIRONMENT=Production`；
- 发布使用 GHCR 同一 digest，保留 N-1；
- 数据库有离机备份与 PITR；
- 有可执行的切换、冒烟和回滚步骤。

不在本项内：Kubernetes、数据库高可用、真实支付渠道上线、P3 的异机灾备。

## 2. 现状与目标

| 维度 | 现状 | 目标 |
| --- | --- | --- |
| 计算 | 开发机 Windows + AppHost | 独立 `prod-app` VM（Linux + Compose） |
| 数据库 | 开发机 Docker 卷 `eshop-postgres-data` | 独立 `prod-db` VM，专用数据盘 |
| 入口 | 华为云 Nginx 443 → frp → 开发机 | 华为云 Nginx → WireGuard/frp → `prod-app` ingress |
| 环境名 | `Development` | `Production` |
| 发布 | 启动时构建，版本清单可能失真 | GHCR digest + `release-images.env`，只 pull |
| 备份 | 同机每日 dump | 离机全量 + WAL 归档/PITR |
| 回滚 | 无自动回滚 | N-1 镜像 + 数据库备份 + 入口切回 |

## 3. 推荐拓扑

```text
公网 → 华为云 Nginx（443/TLS）
      → WireGuard 或 frp
      → prod-app VM（ingress / web / gateway / identity / platform / catalog / shop-api / basket / ordering / eventbus / redis / otel-collector）
      → prod-db VM（PostgreSQL 17 + pgvector，5432 仅私网）
      → 对象存储/NAS（pgBackRest 全量 + WAL，离机）
```

若只有一台物理机：先同 Hyper-V 宿主双 VM；这解决开发/生产同机同卷，但不消除宿主单点，P3 再迁数据库到第二台物理机。

## 4. 必须先确认

| 决策 | 选项 | 建议 | 状态 |
| --- | --- | --- | --- |
| 计算 | 单 VM / 双 VM / 云托管 | 双 VM | 待确认 |
| 数据库 | 应用同机 / 独立 VM / 托管 PG | 独立 VM | 待确认 |
| 磁盘 | 30GB / 扩容 | 入口 30GB；app/db 各 40GB 系统 + 80–100GB 数据 | 待确认 |
| 公网入口 | 华为 Nginx+frp / WireGuard / 公网 IP | 保留华为 Nginx，隧道只开 443 | 待确认 |
| 维护窗口 | 待定 | 低峰 2 小时，含回滚 | 待确认 |
| RPO/RTO | 待定 | RPO ≤ 15 分钟，RTO ≤ 2 小时 | 待确认 |
| 支付网关 | MockPay / 真实 HTTPS | 生产必须真实 HTTPS，不能沿用 stage 的 Staging 例外 | 待确认 |
| 生产数据 | 全量迁移 / 只读快照 | 全量迁移并核对关键计数 | 待确认 |

## 5. 工作分解

### 03A 准备（现在可做，不动生产）

1. 确认 VM/磁盘/网络/入口和窗口；
2. 建 `deploy/production/compose.yml`：
   - 8 个生产镜像 + 基础设施；
   - `ASPNETCORE_ENVIRONMENT=Production`；
   - 不部署 MockPay；
   - 数据库连接指向 `prod-db`；
   - 只发布 ingress 443，其他端口仅内网；
3. 配置 `.env.production`/密钥，权限 0600，不入库；
4. 准备数据库迁移：
   - 旧库 `pg_dumpall`；
   - 新库恢复；
   - 核对 25 个库、关键表计数、迁移版本；
5. 准备 pgBackRest/PITR 与离机存储；
6. 准备 OTel collector、健康检查、告警；
7. 准备 N-1 镜像清单和回滚脚本；
8. 在 stage 用同一 digest 做一次“生产配置”预演（支付网关用真实 HTTPS 测试端点，不用 MockPay）。

### 03B 切换（需审批后执行）

1. 发布窗口开始，停止旧生产写入；
2. 备份旧库并校验；
3. 全量迁移到 `prod-db`，核对计数；
4. 启动 `prod-app`，内部健康检查；
5. 切换华为云 Nginx/frp 到新 ingress；
6. 冒烟：首页、登录、店铺、商品、下单、支付回调、财务凭证；
7. 观察 30–60 分钟；
8. 失败则入口切回旧环境，旧卷保留至少 7 天。

## 6. 验收

- [ ] `prod-app` 与开发机分离，开发无法连接生产库；
- [ ] `ASPNETCORE_ENVIRONMENT=Production`，开发端点关闭；
- [ ] 8 个应用镜像 digest 与 `release-images.tsv` 一致；
- [ ] 生产数据库独立，PITR 可用；
- [ ] 备份在另一台设备/对象存储，恢复演练通过；
- [ ] 入口切换后三条业务链路通过；
- [ ] N-1 镜像可回退，回滚演练有记录；
- [ ] 生产 `/version.json` 与实际镜像一致；
- [ ] 无 MockPay、无固定口令、无明文密钥。

## 7. 回滚

```text
Nginx upstream 切回旧入口
→ 旧 AppHost/卷仍在（至少 7 天）
→ 如新库已写入，保留新库并停止写入，按备份恢复旧库
→ 记录时间、版本、数据和失败原因
```

## 8. 当前状态

- 仅完成任务书与准备清单；
- 未创建生产 VM、未改 DNS/frp、未动 `prod-2026.12.06`；
- 需要用户确认 §4 的决策后才能进入 03A 实施。
