# 手工凭证改用独立的“填制凭证”页

2026-12-01，在主仓库 `D:\netmaui\eShop` 的 MAUI ClientApp 中实现。入口仍是「财务管理 → 会计凭证」，但「填制凭证」不再在凭证列表下方展开纵向表单，而是打开独立的填制页，覆盖列表区域并保留经营导航。列表、凭证详情、过账、红冲、期间和权限规则未改。

设计稿经用户确认后实施；[静态预览](evidence/voucher-entry-sheet/01-design-preview.png) 是实施前的 HTML 效果图，不是运行中 App 的截图。

## 界面

- 抬头：记账凭证、凭证字号、日期、原单资料、备注、制单人。
- 表格：摘要｜会计科目｜辅助核算｜借方金额｜贷方金额，金额列上方保留“亿 千 百 十 万 千 百 十 元 角 分”数位尺。
- 合计行、借贷平衡／差额提示、人民币大写、有效分录条数。
- 顶部：插入分录、返回凭证列表、保存草稿；长表单底部重复保存入口。
- 与畅捷通有意不同：不显示尚未生成的“记-xxx”凭证号；不虚构审核、记账、出纳、主管签名；附单据数不手工填写，保存后按实际附件显示。

## 录入规则

- 手工凭证金额精确到分，最多两位小数；后端仍接受四位小数，供业务单据自动生成的凭证使用。
- 每行只能填借方或贷方，填入一侧时自动清空另一侧；合计和大写随录入实时更新。
- 摘要按 Enter 直接打开科目选择；科目按编码或名称搜索，仅列出启用的末级科目。
- 辅助项和四个辅助对象编号收进「辅助核算」弹窗；手工凭证可以留空，弹窗说明通常由原单生成。
- 空行不提交；有效分录至少两条，借贷必须相等，科目必须为启用的明细科目。
- 保存只生成草稿；过账、红冲、结账后的只读限制继续由原页面和后端校验。
- 已录入内容时返回列表会提示“放弃填制凭证”，避免误丢分录；切换店铺或离开页面由页面作用域关闭填制页。

## 实现位置

- `src/ClientApp/Views/ShopFinanceVouchersView.Entry.cs`：独立填制页、表格、科目选择、辅助核算和保存。
- `src/ClientApp/Views/VoucherEntryAmount.cs`：两位小数解析、合计格式和人民币大写。
- `src/ClientApp/Views/VoucherEntryCells.cs`：凭证表格输入框的跨平台无边框映射，由凭证页构造时注册。
- `src/ClientApp/Views/VoucherModal.cs`：科目和辅助核算弹窗。
- `src/ClientApp/Views/ShopFinanceVouchersView.cs`：入口改为「填制凭证」，移除旧的内嵌草稿表单。
- `src/ClientApp/Views/ShopAccountingPage.cs` 未改；期初和更正表单继续使用原 `JournalLine`。

## 验证

Windows Debug 构建通过，0 警告、0 错误；Android Debug（net10.0-android，x64）构建亦通过，0 错误，保留 3 个既有的 XA4301 重复原生库警告。客户端单测全量 865 项，858 项通过；7 项既有失败与本改动无关：

- `SystemMaintenanceGroupsExistingRoutesAndRevealsSearchAndCurrentPage`
- `SearchFiltersPermittedItemsAndSelectionChangesOnePanel`
- `DetailCartActionUsesCapturedShopAndRejectsLaterShopChanges`
- `ProductionJsonContextKeepsLegacyDefaultsAndRoundTripsExtendedContract`
- `GuestSeesShopAndLoginHintWithoutReadingCustomerOrdersOrCoupons`
- `ProfileOrdersAndCartHaveSeparateDestinations`
- `WorkspaceCartCommandOpensMyCartAndRetainsItsStore`

这些断言分别涉及经营导航菜单数量、购物车路由和店铺目录 JSON 类型数量，均是当前未提交工作区中的导航／序列化改动，凭证页未参与。新增的 `VoucherEntryAmountTests` 18/18 通过，覆盖两位小数、千分位、合计格式、人民币大写和非法金额。

本机 Aspire／PostgreSQL 后端未启动，未执行登录后的真实填制操作；构建和测试结果见 [client-build-and-tests.txt](evidence/voucher-entry-sheet/client-build-and-tests.txt)，完整测试输出见 [client-tests.txt](evidence/voucher-entry-sheet/client-tests.log)。
