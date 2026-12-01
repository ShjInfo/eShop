# 网页端填制凭证页

2026-12-01，在主仓库 `D:\netmaui\eShop` 的 WebApp 中实现。网页会计凭证列表的「填制凭证」现在进入独立页面 `/operations/work/vouchers/new`，不再使用通用经营字段表单逐项填写科目编码和借贷金额。

## 流程

- 入口：`/operations/work/vouchers` 的「填制凭证」按钮；不在页面内展开通用“新建凭证草稿”表单。
- 页面先按当前账号、店铺、岗位和写入模式读取经营范围，并向服务端取得本次操作的加密令牌；金额、科目、期间和权限最终仍由后端校验。
- 填完后点「核对并继续」，进入原有核对页；核对页确认后才提交到本店，不跳过确认步骤。
- 保存只生成草稿；过账、红冲、原单资料和期间规则沿用现有凭证接口。

## 界面与交互

- 记账凭证抬头、日期、原单资料说明、备注和制单人。
- 摘要｜会计科目｜辅助核算｜借方金额｜贷方金额表格；金额列保留“亿 千 百 十 万 千 百 十 元 角 分”数位尺。
- 金额精确到分（两位小数）；借贷只填一侧，另一侧自动清空；合计、借贷平衡和人民币大写实时更新。
- 摘要按 Enter 聚焦科目；科目按编码或名称模糊查找本店启用的明细科目；Enter 可选中第一项；金额按 Enter 进入下一条分录。
- 空行不提交；有效分录至少两条、借贷相等才能提交；错误显示在表单顶部。
- 「插入分录」复制上一条摘要；每条分录可单独删除。
- 辅助核算列保留自由填写的辅助项；四个辅助对象编号没有放进网页表格，手工凭证可留空，需要完整辅助对象时可继续使用客户端的辅助核算弹窗。

## 实现位置

- `src/WebApp/Components/Pages/Workspace/VoucherEntry.razor`：独立页面、操作令牌、科目加载和表单。
- `src/WebApp/Services/Operations/VoucherEntryAccounts.cs`：只保留启用明细科目并映射辅助核算名称。
- `src/WebApp/wwwroot/css/voucher-entry.css`：凭证表格、数位尺和科目候选样式。
- `src/WebApp/wwwroot/js/voucher-entry.js`：增删分录、科目搜索、借贷互斥、合计与大写、提交校验。
- `src/WebApp/Components/Pages/Workspace/BusinessOperations.razor`：凭证模块的“新建凭证草稿”入口改为「填制凭证」。
- `src/WebApp/Services/Operations/WebOperationCatalog.cs`：操作标题改为「填制凭证」。

## 验证

- WebApp Debug 构建：0 警告、0 错误（`aspire resource webapp rebuild` 重新构建并重启运行中的 WebApp，0 警告、0 错误）。
- WebApp 单测：158 项，155 项通过；本轮新增的 `VoucherEntryAccountTests` 3/3 通过。其余 3 项失败为既有页面导航断言，与本页无关。
- 运行中的 WebApp 已打开真实页面（登录账号 shjinfo，店铺“山海经信息”），确认页面结构、表格、按钮和服务端令牌加载正常；本机核对页与真实保存未提交，避免生成测试凭证。
- 金额大写和合计在独立静态页面中验证：860.00 → 捌佰陆拾元整，100000.05 → 壹拾万元零伍分。

设计预览：[01-design-preview.png](evidence/voucher-entry-web/01-design-preview.png)。

## 版本库状态

本轮网页改动依赖 WebApp 经营操作整套代码。该套代码（凭证列表、通用操作页、经营服务、布局及 CSS/JS）在当前工作区仍是未纳入版本库的新文件；只提交本页和入口会产生一个依赖缺失、无法构建的提交。提交范围需另行确认后处理。
