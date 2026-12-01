# P1-D2b 实施卡 · 商家议事会工作台 UI

- **来源**：`docs/ClientApp-改动清单.md` 第 17 步
- **前置**：P1-D2a（规则引擎 + 投票端）
- **估算**：2 人日
- **交付**：一个 PR + 全流程截图 + 角色可见性矩阵 + 两个修复的前后对比

---

## 〇、要解决的问题

D2a 的 `CommitteeView` 只有：刷新、提案选择、详情、三个投票按钮、时间线。

缺的是：

1. **创建提案**的表单；
2. **附议**按钮；
3. 管理员的 **open / start-voting / close / publish**；
4. 刷新后详情被清空（`ui-06-refresh-blank.jpg`）；
5. 投票后按钮仍可见，再点 409（`ui-03-after-vote.jpg`）。

D2b 只做这些，不改规则引擎。

---

## 一、页面结构

```
商家议事会
├─ 顶部：刷新 ｜ 新建提案（仅委员）
├─ 新建提案面板（可折叠）
│   ├─ 标题 Entry
│   ├─ 正文 Editor
│   ├─ 类别 Picker：规则 / 预算 / 费率
│   └─ 账本月份 Entry（yyyy-MM，仅预算/费率显示）
├─ 提案 Picker
├─ 详情：标题、状态/结果、正文、引用账本、聚合票数
├─ 动作条（按角色与状态显示）
│   ├─ 委员：附议 ｜ 赞成 / 反对 / 弃权
│   └─ 管理员：开启 ｜ 开始投票 ｜ 关闭 ｜ 公示
└─ 时间线 + 状态提示
```

---

## 二、角色 × 状态可见矩阵

| 动作 | 规则类/预算类 | 可见条件 |
|---|---|---|
| 新建提案 | 都可 | 当前用户是有效委员 |
| 附议 | 都可 | 状态 open、是委员、不是作者、未附议过 |
| 开启 | 都可 | 状态 draft、管理员 |
| 开始投票 | 都可 | 状态 open、管理员、已有至少 1 个附议 |
| 赞成/反对/弃权 | 都可 | 状态 voting、是 elector、未投过 |
| 关闭 | 都可 | 状态 voting、管理员 |
| 公示 | 都可 | 状态 closed、管理员 |
| 查看 | 都可 | 店主/委员/管理员；草稿仅作者与管理员 |

实现上依赖详情接口返回的 `canManage`、`canVote`，并**新增三个只读字段**（不破坏旧契约）：

```
isMember   当前用户是否有效委员
canSecond  是否可附议（open + 委员 + 非作者 + 未附议）
hasVoted   当前用户是否已投票
```

---

## 三、接口映射

全部复用 D2a 已有端点，不新增流程：

```
POST /api/governance/committee/proposals           创建
POST /api/governance/committee/proposals/{id}/second
POST /api/governance/committee/proposals/{id}/open
POST /api/governance/committee/proposals/{id}/start-voting
POST /api/governance/committee/proposals/{id}/vote   { choice }
POST /api/governance/committee/proposals/{id}/close
POST /api/governance/committee/proposals/{id}/publish
GET  /api/governance/committee/proposals/{id}
```

`GET` 只加 `isMember`、`canSecond`、`hasVoted` 三个字段，不改已有字段。

---

## 四、两个修复

**F1 · 刷新保留当前提案**

`RefreshAsync` 先记住 `_loadedId`，刷新列表后重新选中并 `LoadAsync`；找不到才清空。不再无条件 `ClearDetail()`。

**F2 · 投票后禁用按钮**

`OnVote` 成功后置 `_hasVoted=true`，三个按钮 `IsEnabled=false`，显示“已投票”。再次进入详情时用 `hasVoted` 恢复该状态，不依赖 409 兜底。

---

## 五、交互细节

- **创建表单**
  - 标题 ≤200、正文 ≤20000；
  - 类别选“预算/费率”时显示账本月份，格式 `yyyy-MM`；
  - 提交成功后刷新列表并选中新提案；
  - 400/409 的错误 `detail` 直接显示在状态栏，不显示原始状态码。
- **附议**
  - 成功后刷新详情；作者看不到附议按钮。
- **管理员动作**
  - 关闭、公示前弹确认框（不可逆）；
  - 成功后刷新详情与列表。
- **账本门槛**
  - 预算/费率提案未填月份 → 客户端拦一次，服务端 400/409 再兜底；
  - 错误提示要能看懂：“须引用已发布且经财务核验的正式账本批次。”
- **只读**
  - 店主、非委员看不到创建/附议/管理按钮；
  - 草稿对非作者不可见（沿用 D2a 的列表过滤）。

---

## 六、验收清单（我按这个验）

- [ ] UI 走完 创建→开启→附议→开始投票→投票→关闭→公示，全程不调 API。
- [ ] 创建表单支持规则/预算/费率；预算/费率必须填账本月份。
- [ ] 引用 fixture 批次返回可读错误，不创建提案。
- [ ] 委员能附议；作者看不到附议按钮。
- [ ] 管理员能开启/开始投票/关闭/公示；非管理员看不到这些按钮。
- [ ] 投票后三个按钮禁用并显示“已投票”；重复投票不再发生。
- [ ] 刷新后当前提案仍在，详情不空白。
- [ ] 店主只读：无创建/附议/管理/投票按钮，关闭后能看到结果。
- [ ] 409/403 都转成可读文案。
- [ ] 构建 0 错误；截图覆盖创建、open、voting、closed、published、店主视角。

---

## 七、约束

- 不改 D2a 的已有字段与状态机；只允许新增只读字段。
- 不做线上签章、提案编辑/撤回、代投。
- 不新建第二套委员会页面；在现有 `CommitteeView` 上扩展。
- 投票端原有行为不能回退：列表、详情、时间线、投票按钮要保留。
