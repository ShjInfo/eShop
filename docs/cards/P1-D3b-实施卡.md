# P1-D3b 实施卡 · 小区集采角色工作台与收件

- **来源**：`docs/ClientApp-改动清单.md` 第 17 步
- **前置**：P1-D1（账本）、P1-D2（委员会）、P1-D3a（核心链路）
- **估算**：3 人日
- **交付**：一个 PR + 11 个页面截图 + 财务收件日志 + 收件箱用例 + D1 复用截图

---

## 〇、页面形态先定

- **本轮做服务端渲染的按角色路由**，沿用现有 `GroupBuyingPages.cs` 技术栈，不重写 MAUI 原生采购页。
- 统一工作台 `/group-buying` 只留给平台管理员做内部工具，或直接下线；**不再作为对外交付页面**。
- MAUI 原生采购页另开卡（`P1-D3c`），不在本轮 3 天内。

## 一、页面清单（11 个）

**平台端 4**

| 路由 | 页面 | 主要内容 |
|---|---|---|
| `/group-buying/admin/clusters` | 簇管理 | 簇列表、成员、角色、中转点 |
| `/group-buying/buyer/campaigns` | 活动编辑 | 品类、供应商、阶梯价、窗口、截单、到货 |
| `/group-buying/buyer/quotes` | 报价审议 | 报价、组长意见、通过/驳回 |
| `/group-buying/finance/settlement` | 分账结算 | 按店/品类、损耗、服务费、导出 |

**店铺端 3**

| 路由 | 页面 | 主要内容 |
|---|---|---|
| `/group-buying/shop/hall` | 集采大厅 | 本簇活动、阶梯价进度、报名/改量 |
| `/group-buying/shop/orders` | 我的集采 | 订单、收货确认、争议 |
| `/group-buying/shop/reconciliation` | 集采对账 | 节省额、发票、历史 |

**小区长端 2**

| 路由 | 页面 | 主要内容 |
|---|---|---|
| `/group-buying/captain/receive` | 中转点收货 | 到货单、点数、损耗 |
| `/group-buying/captain/distribution` | 分货清单 | 按店分货、取货确认 |

**委员会 2（只读）**

| 路由 | 页面 | 主要内容 |
|---|---|---|
| `/group-buying/committee/quotes` | 报价审议记录 | 历史报价、审议意见 |
| `/group-buying/committee/ledger` | 月度账本 | 采购额、节省额、服务费（复用 D1） |

## 二、角色可见矩阵

图例：✅ 可操作　👁 只读　— 不可见

| 页面 | admin | buyer | finance | leader | member | captain |
|---|---|---|---|---|---|---|
| 簇管理 | ✅ | 👁 | 👁 | 👁 | — | — |
| 活动编辑 | 👁 | ✅ | — | 👁 | — | — |
| 报价审议 | 👁 | ✅ | — | 👁（本簇） | — | — |
| 分账结算 | 👁 | — | ✅ | — | 👁（自己） | — |
| 集采大厅 | 👁 | 👁 | 👁 | ✅ | ✅ | 👁 |
| 我的集采 | — | — | — | ✅ | ✅ | — |
| 集采对账 | 👁 | — | ✅ | ✅ | ✅（自己） | — |
| 中转点收货 | 👁 | — | — | — | — | ✅ |
| 分货清单 | 👁 | — | — | — | — | ✅ |
| 报价审议记录 | 👁 | 👁 | — | ✅ | — | — |
| 月度账本 | ✅ | 👁 | 👁 | ✅ | ✅（本簇） | ✅（本簇） |

**要求**：页面导航只渲染当前角色可见的入口；直接访问无权限路由返回 403 页面，而不是“先显示再报错”。

## 三、财务收件

现在 `GroupBuyingEndpoints.cs` 的 `NotifyAsync` 只发给 `groupbuy.member`，财务收不到分账通知。

**改法**：`kind = 分账完成` 时，收件人 = 簇成员 ∪ 角色 `PlatformProcurementFinance` 的账号；用 `UNION` 去重，避免财务同时是成员时重复。

- 只给“分账完成”加财务，其他节点不扩；
- 写 `groupbuy.notice` 与 `PlatformPrivateMessage` 两处，保持现有结构；
- 验收：财务登录后 `/api/messages` 能看到该条，未读数 +1。

## 四、客户端收件箱

- 消息已写入 `PlatformPrivateMessage`（`FromSubject='group-buying'`）；
- `/api/messages` 返回后，`NotificationsView` 要能显示主题、正文、时间；
- 未读数、已读、线程详情要正常；
- 用例：给某店铺发一条“截单提醒”，该账号登录客户端，收件箱出现，点开能看到正文，未读数从 0 变 1、读完归 0。

## 五、D1 复用

- D1 的 `LedgerView` 增加“集采”页签，调用 `/api/group-buying/public/ledger`；
- 删除 `/group-buying/ledger` 独立 HTML 页，或 301 到 `LedgerView`；
- 验收：在 `LedgerView` 的集采页签看到采购额 1,440、节省额 720、服务费 28.80，与 D3a 查询一致。

## 六、验收清单（我按这个验）

- [ ] 11 个页面按角色可访问，越权返回 403 页面。
- [ ] 导航只显示当前角色可见入口；member 看不到簇管理/分账。
- [ ] 财务收到“分账完成”通知，未读数正确。
- [ ] 客户端收件箱能显示集采消息并点开。
- [ ] D1 `LedgerView` 集采页签显示三个数，数值与 D3a 一致。
- [ ] 独立 ledger 页已删除或重定向。
- [ ] 统一工作台不再对非管理员开放。
- [ ] 20 店核心链路回归通过（D3a 的验收脚本重跑）。

## 七、约束

- 不新建聊天系统；收件复用 `PlatformPrivateMessage` + `/api/messages`。
- 不做生鲜、多级分销。
- 不重复实现账本：集采数字只从 `/api/group-buying/public/ledger` 取，D1 只做展示。
- 本轮只做服务端页面；MAUI 原生采购页另开卡，不混进这个 PR。
