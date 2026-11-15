# P1-D1b 实施卡 · 月结发布与真实 P&L 勾稽

- **来源**：`docs/ClientApp-改动清单.md` 第 15 步
- **前置**：P1-D1a（查询/权限/导出）
- **估算**：2.5 人日
- **交付**：一个 PR + 真实月份勾稽表 + 发布幂等日志 + Windows MAUI 保存截图

---

## 〇、要解决的问题

D1a 的账本读的是 `dbo.platform_pnl_monthly`，但这张表**没有任何写入方**：验收是手工 `INSERT` 的 fixture，生产上线后账本会一直 404。

D1b 只做一件事：**让这张表有真实、可追溯的来源**，并且能和财务月结对上。

## 一、数据链路

```
财务月结明细（行）
  → dbo.platform_pnl_line（导入，带 source_reference）
  → 月结汇总（close，写 platform_pnl_monthly，published_at = NULL）
  → 发布（publish，published_at = now()）
  → D1a 的 GET /api/governance/ledger 读已发布快照
```

### 表

| 表 | 字段 |
|---|---|
| `dbo.platform_pnl_line` | id、month_start、category（revenue/cost）、amount、source_reference、imported_at、imported_by |
| `dbo.platform_pnl_monthly`（已有） | month_start、revenue、cost、covered_shops、eligible_shops、service_fee_rate、source_reference、published_at |
| `dbo.platform_pnl_close_audit` | month_start、action（import/close/publish/reopen）、actor、reason、created_at |

约束：

- `month_start` 必须是当月 1 日；
- 同一 `month_start + source_reference` 的导入**幂等**（重复导入不叠加）；
- `published_at IS NULL` 表示“已汇总未发布”，D1a 仍返回 404；
- 已发布月份不允许静默改数，改数必须走 reopen + 审计。

## 二、接口

```
POST /api/governance/ledger/lines/import   （平台管理员）
  { month, sourceReference, lines: [{ category: "revenue"|"cost", amount }] }

POST /api/governance/ledger/close          （平台管理员）
  { month, coveredShops, eligibleShops, serviceFeeRate, sourceReference }

POST /api/governance/ledger/publish        （平台管理员）
  { month }

POST /api/governance/ledger/reopen         （平台管理员，可选）
  { month, reason }

GET  /api/governance/ledger?month=...      （店主，D1a 已有）
  → 增加 sourceReference、publishedAt
```

规则：

- `import`：先删同月同 source 的旧行再插入（幂等），或按 `(month, source, category)` 唯一约束 `ON CONFLICT`；
- `close`：`revenue = sum(revenue 行)`、`cost = sum(cost 行)`；`coveredShops ≤ eligibleShops`；`serviceFeeRate` 在 `0..0.03`；写快照并把 `published_at` 置空；
- `publish`：快照必须已 close；`published_at` 为空才写，已发布直接返回成功（幂等）；
- `reopen`：清空 `published_at` 并写审计；D1a 立即回到 404，直到重新发布。

## 三、角色与权限

| 动作 | 允许角色 |
|---|---|
| 导入明细、close、publish、reopen | `PlatformAdministrators` |
| 查询、导出 | `Registered`（非 Guests） |
| 匿名 / 访客 | 401 |

写接口对店主返回 403，不是 405（405 只用于“方法不存在”，这里方法存在但无权）。

## 四、勾稽方法

1. 财务给出当月 P&L 明细（收入行、成本行）与月结批次号；
2. 导入后独立求和，与快照逐项比对：

| 项 | 校验 |
|---|---|
| 收入 | `snapshot.revenue = Σ revenue 行`，差 ≤ 0.01 |
| 成本 | `snapshot.cost = Σ cost 行`，差 ≤ 0.01 |
| 净收益 | `revenue − cost`，与快照一致 |
| 覆盖率 | `coveredShops / eligibleShops`，与财务口径一致 |
| 服务费率 | 在 `0..0.03`，与月结费率一致 |
| 来源 | `source_reference` 与财务批次号一致 |

3. 把勾稽结果写进交付说明：批次号、月份、两边的收入/成本/净收益、差异。

## 五、展示

- `GET /api/governance/ledger` 增加 `sourceReference`、`publishedAt`；
- `LedgerView` 在“覆盖率/费率”下方加一行“数据来源：{sourceReference}”；
- 导出 PDF/CSV 同步增加“数据来源”“发布时间”两行；
- 不做后台管理页，本轮发布走管理员 API（curl/脚本），页面化放后续卡。

## 六、MAUI 保存点验

Windows 上手工执行：

1. 打开“我的 → 平台公开月度账本”；
2. 选 2026-11，查询；
3. 点“保存 PDF”，确认文件落到目标目录、能打开、中文正常；
4. 点“保存 CSV”，确认内容含月份、生成时间、来源、全部数字。

截图存档。

## 七、验收清单（我按这个验）

- [ ] 真实月份导入 → close → publish 后，账本 200，数字与明细独立求和一致（差 ≤ 0.01）。
- [ ] 快照 `source_reference` 与财务批次号一致，并在响应/导出/页面展示。
- [ ] 重复 import、重复 publish 幂等，不产生重复行、不重复改时间。
- [ ] 未 close 或未 publish 的月份仍返回 404。
- [ ] 店主调用 import/close/publish 返回 403；匿名 401。
- [ ] reopen 后回到 404，审计有 actor、原因、前后状态。
- [ ] Windows MAUI 保存 PDF/CSV 成功，文件可打开。
- [ ] 时区统一：月份按 Asia/Shanghai 取月界，`generatedAt` 标注 UTC 或本地。

## 八、约束与风险

- **不做记账引擎**：明细来自财务月结，平台只汇总、发布、展示。
- **不做实时 P&L**：月结后才发布。
- **不改 D1a 的查询契约**：只加字段，不改已有字段。
- 风险：P&L 科目口径、覆盖率口径、费率口径要与财务先对齐；口径没定之前不要导入，避免把错数公开出去。
- 已发布月份改数必须走 reopen + 审计，禁止直接 UPDATE。
