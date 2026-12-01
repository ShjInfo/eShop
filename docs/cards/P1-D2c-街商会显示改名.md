# P1-D2c 实施卡 · 街商会显示改名

- **来源**：2026-11-17 命名决定；2026-11-21 按用户要求统一界面名称为“商家议事会”
- **估算**：0.1 人日（只改显示名）
- **交付**：一个 commit + 两张截图 + grep 结果

---

## 〇、决定

- 对外全称：**商家议事会**
- 英文：**Neighborhood Merchant Council**
- 简称：**街商会**
- 代码内部：`committee` 表、`/api/governance/committee`、类名**不动**

---

## 一、范围内

| 位置 | 文案范围 | 统一名称 |
|---|---|---|
| `src/ClientApp/Views/Governance/CommitteeView.xaml` 的 `Title` | 页面标题 | **商家议事会** |
| `src/ClientApp/Views/ProfileView.xaml` 的入口按钮 | 入口名称 | **商家议事会** |
| `docs/ClientApp-改动清单.md`、`docs/clientapp-backlog.json` 中 D2 相关标题 | 功能标题 | 商家议事会 |

---

## 二、不做

- 不改 `/api/governance/committee`；
- 不改 `committee.*` 表名、schema；
- 不改 `CommitteeView`/`CommitteeEndpoints` 类名；
- 不做数据库迁移；
- 不改 V9 历史文档（V10 起用新名）。

---

## 三、验收清单

- [ ] UI 页面标题显示“商家议事会”。
- [ ] 「我的」入口按钮显示新名（或“议事会”）。
- [ ] 全文检索确认 UI 文案使用统一名称，无旧显示名残留。
- [ ] Windows 构建 0 错误、0 警告。
- [ ] 没有改 API、schema、类名。
- [ ] 提交只含 2 个 XAML 与文档标题。

---

## 四、核验方式

- 页面与入口截图；
- `grep` 结果；
- `git show --stat` 边界。
