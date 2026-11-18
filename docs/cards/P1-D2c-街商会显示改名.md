# P1-D2c 实施卡 · 街商会显示改名

- **来源**：2026-11-17 命名决定
- **估算**：0.1 人日（只改显示名）
- **交付**：一个 commit + 两张截图 + grep 结果

---

## 〇、决定

- 对外全称：**街坊商家议事会**
- 英文：**Neighborhood Merchant Council**
- 简称：**街商会**
- 代码内部：`committee` 表、`/api/governance/committee`、类名**不动**

---

## 一、范围内

| 位置 | 现在 | 改为 |
|---|---|---|
| `src/ClientApp/Views/Governance/CommitteeView.xaml` 第 4 行 `Title` | 商家委员会 | **街坊商家议事会** |
| `src/ClientApp/Views/ProfileView.xaml` 第 715 行按钮 | 商家委员会 | **街坊商家议事会**（宽度不够可用“街商会”） |
| `docs/ClientApp-改动清单.md`、`docs/clientapp-backlog.json` 中 D2 相关标题 | 商家委员会 | 街坊商家议事会 |

---

## 二、不做

- 不改 `/api/governance/committee`；
- 不改 `committee.*` 表名、schema；
- 不改 `CommitteeView`/`CommitteeEndpoints` 类名；
- 不做数据库迁移；
- 不改 V9 历史文档（V10 起用新名）。

---

## 三、验收清单

- [ ] UI 页面标题显示“街坊商家议事会”。
- [ ] 「我的」入口按钮显示新名（或“议事会”）。
- [ ] `grep -r "商家委员会" src/` 在 UI 文案中为 0。
- [ ] Windows 构建 0 错误、0 警告。
- [ ] 没有改 API、schema、类名。
- [ ] 提交只含 2 个 XAML 与文档标题。

---

## 四、核验方式

- 页面与入口截图；
- `grep` 结果；
- `git show --stat` 边界。
