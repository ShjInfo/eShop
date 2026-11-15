# P1-D1b 评审记录 · 月结发布与真实 P&L 勾稽

- **结论：机制通过；真实财务批次未勾稽，D1b 不关单**
- 卡片：P1-D1b（第 15 步，2.5 人日）
- 评审时间：2026-11-15
- 状态：改动未提交；隔离服务已停止

---

## 一、我从 Codex 窗口读到的结果

> P1-D1b 已在 D:\netmaui\eShop 实现。隔离验收和 Windows MAUI 保存通过。正式财务批次与勾稽待补。改动留在工作区，未提交。

并读到接口清单表：`POST /lines/import`、`POST /close`、`POST /publish`、`POST /reopen`、`GET`（含 `sourceReference`、`publishedAt`）。

读取方式：`mcp__windows__Snapshot` 取窗口 UI 树 + 截图，再对照 `.codex/p1-d1b` 里的日志与 CSV 复核。

---

## 二、通过的部分

| 项 | 结果 | 证据 |
|---|---|---|
| 权限边界 | ✅ | 四个管理员接口对店主 403、匿名 401 |
| 导入幂等 | ✅ | 同批次重复导入返回 `changed=false`；发布后导入 409 |
| 状态机 | ✅ | 未 close 发布 409；未 publish 查询 404；reopen 后回 404 |
| 分账勾稽 | ✅（fixture） | `reconciliation.csv` 六项差异全为 0 |
| 来源展示 | ✅ | CSV/GET 返回 `D1B-FIXTURE-2026-11` 与 `publishedAt` |
| 已发布保护 | ✅ | 触发器 `guard_published_platform_pnl_line` 拒绝直接改已发布明细 |
| 审计 | ✅ | import/close/publish/reopen 均写 before/after 状态 |
| MAUI 保存 | ✅ | `maui-pdf-saved.png`、`maui-csv-saved.png`、`maui-saved-ledger.pdf/csv` |
| 构建 | ✅ | Windows MAUI 与平台 API 均 0 错误 |

机制部分做得扎实：按月 advisory lock、发布幂等、reopen 审计、已发布明细触发器，该有的边界都有。

---

## 三、唯一阻塞：真实批次

勾稽表的 “Fixture” 列是 `D1B-FIXTURE-2026-11`，不是财务月结批次。也就是说，D1b 验收清单第一条“真实月份账本与财务月结一致”**尚未发生**。

这不是代码问题，是数据问题：机制已经能接真实批次，但还没接。

**在首个真实批次导入并勾稽前，D1b 不关单。**

---

## 四、一个设计风险

`close` 汇总的是**当月全部明细行**：

```sql
FROM dbo.platform_pnl_line WHERE month_start=@month
HAVING count(*) FILTER (WHERE source_reference=@source)>0
```

而 `source_reference` 只记录 close 时传入的批次。如果一个月有多批（例如月末补录、重述），会出现：

- 多批金额被一起加总，但来源只显示最后一批；
- 重述批次如果是“替换”而不是“追加”，会重复计算。

建议二选一：

1. `close` 只汇总指定 `source_reference` 的行；或
2. 保留“全部行”，但要求财务用 `reopen + 重新导入替换` 处理重述，并在 `source_reference` 里写明“含 N 批”。

## 五、两个小项

1. `close` 的 `HAVING` 只校验指定批次存在，不校验金额与批次一致；补一条“close 金额 = 该批次明细和”的断言。
2. 审计的 `reason` 在 import/close 时被写成 `source`，语义混在一起；建议 import/close 用批次号、reopen 用原因，分开字段。

---

## 六、建议

- **D1b 保持未关闭**，等首个真实财务批次；
- D2 可以开始搭页面，但委员会上线前必须用真实账本，不能用 fixture；
- 若要把“首月真实勾稽”单独跟踪，可加 `D1c`（0.5 人日，纯运营导入 + 勾稽），不必再动代码。
