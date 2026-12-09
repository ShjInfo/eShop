# 数据库函数与触发器契约清单

> 工作编号：WK-20261209-05 · 2026-12-09
> 依据：评审 §9（31 个函数名、31 个触发器定义）
> 机器清单：[database-object-inventory.json](database-object-inventory.json)

## 1. 结论

- 函数：**31 个名字，36 个定义**（同名函数在后续迁移中重定义）；
- 触发器：**27 个名字，31 个定义**（`gl_source_period_guard` 复用在多张表）；
- 首批覆盖：库存、POS 销售、凭证、资金流水、收款分配、班次快照、积分；
- 平台财务/总账、POS/库存/凭证、任务券/积分、聊天等对象均已建立测试映射；平台财务新增 6 项契约测试。

## 2. 函数清单

| 函数 | 定义数 | 来源 | 覆盖 | 测试 |
| --- | ---: | --- | --- | --- |
| `dbo.chat_message_changed` | 1 | `src/PlatformAdmin.API/Chat.Schema.sql:114` | covered | `tests/PlatformAdmin.UnitTests/ChatTests.cs` |
| `dbo.guard_published_platform_pnl` | 1 | `src/PlatformAdmin.API/Schema.sql:587` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `dbo.guard_published_platform_pnl_line` | 1 | `src/PlatformAdmin.API/Schema.sql:610` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `dbo.inventory_consume` | 1 | `src/Shared/ShopSchema/0002_Inventory.sql:312` | covered | `tests/Shop.FunctionalTests/InventoryPostingTests.cs` |
| `dbo.inventory_expire` | 1 | `src/Shared/ShopSchema/0002_Inventory.sql:389` | covered | `tests/Shop.FunctionalTests/InventoryPostingTests.cs` |
| `dbo.inventory_outflow_amount` | 1 | `src/Shared/ShopSchema/0002_Inventory.sql:128` | covered | `tests/Shop.FunctionalTests/InventoryPostingTests.cs` |
| `dbo.inventory_pos_sale` | 1 | `src/Shared/ShopSchema/0029_RealTimeStock.sql:74` | covered | `tests/Shop.FunctionalTests/ShopPosTests.cs`<br>`tests/Shop.FunctionalTests/ShopPosConcurrencyTests.cs` |
| `dbo.inventory_post` | 3 | `src/Shared/ShopSchema/0002_Inventory.sql:136`<br>`src/Shared/ShopSchema/0007_PurchaseReturns.sql:33`<br>`src/Shared/ShopSchema/0008_StocktakeTransfer.sql:51` | covered | `tests/Shop.FunctionalTests/InventoryPostingTests.cs` |
| `dbo.inventory_release` | 1 | `src/Shared/ShopSchema/0002_Inventory.sql:274` | covered | `tests/Shop.FunctionalTests/InventoryPostingTests.cs` |
| `dbo.inventory_reserve` | 2 | `src/Shared/ShopSchema/0002_Inventory.sql:220`<br>`src/Shared/ShopSchema/0029_RealTimeStock.sql:21` | covered | `tests/Shop.FunctionalTests/InventoryPostingTests.cs` |
| `dbo.member_point_available` | 1 | `src/Shared/ShopSchema/0030_MemberPointLots.sql:76` | covered | `tests/Shop.FunctionalTests/ShopPointLotTests.cs` |
| `dbo.member_point_expire` | 1 | `src/Shared/ShopSchema/0030_MemberPointLots.sql:17` | covered | `tests/Shop.FunctionalTests/ShopPointLotTests.cs` |
| `dbo.member_point_post` | 1 | `src/Shared/ShopSchema/0030_MemberPointLots.sql:36` | covered | `tests/Shop.FunctionalTests/ShopPointLotTests.cs` |
| `dbo.pos_protect_close_snapshot` | 1 | `src/Shared/ShopSchema/0027_PosShiftClose.sql:17` | covered | `tests/Shop.FunctionalTests/ShopPosShiftCloseTests.cs` |
| `dbo.reject_fund_transaction_mutation` | 1 | `src/Shared/ShopSchema/0009_Funds.sql:44` | covered | `tests/Shop.FunctionalTests/ShopFundsTests.cs` |
| `dbo.reject_payment_allocation_mutation` | 1 | `src/Shared/ShopSchema/0015_OpenItems.sql:75` | covered | `tests/Shop.FunctionalTests/ShopOpenItemTests.cs` |
| `dbo.require_platform_member_link` | 1 | `src/Shared/ShopSchema/0041_PlatformMembershipPrerequisite.sql:3` | covered | `tests/Shop.FunctionalTests/ShopClaimedCouponTests.cs` |
| `dbo.shop_coupon_guard_issuance` | 1 | `src/Shared/ShopSchema/0033_CouponIssuanceControl.sql:4` | covered | `tests/Shop.FunctionalTests/ShopTaskCouponTests.cs` |
| `dbo.shop_gross_profit_events` | 2 | `src/Shared/ShopSchema/0012_GrossProfit.sql:6`<br>`src/Shared/ShopSchema/0049_WholesaleRefunds.sql:24` | covered | `tests/Shop.FunctionalTests/ShopGrossProfitTests.cs` |
| `dbo.shop_task_event` | 2 | `src/Shared/ShopSchema/0032_TaskCoupons.sql:39`<br>`src/Shared/ShopSchema/0033_CouponIssuanceControl.sql:13` | covered | `tests/Shop.FunctionalTests/ShopTaskCouponTests.cs` |
| `dbo.shop_task_payment` | 1 | `src/Shared/ShopSchema/0032_TaskCoupons.sql:94` | covered | `tests/Shop.FunctionalTests/ShopTaskCouponTests.cs` |
| `dbo.shop_task_period` | 1 | `src/Shared/ShopSchema/0032_TaskCoupons.sql:32` | covered | `tests/Shop.FunctionalTests/ShopTaskCouponTests.cs` |
| `dbo.sync_product_stock` | 1 | `src/Shared/ShopSchema/0002_Inventory.sql:118` | covered | `tests/Shop.FunctionalTests/InventoryPostingTests.cs` |
| `dbo.voucher_check_balance` | 1 | `src/Shared/ShopSchema/0014_Vouchers.sql:86` | covered | `tests/Shop.FunctionalTests/ShopVoucherTests.cs` |
| `dbo.voucher_guard` | 1 | `src/Shared/ShopSchema/0014_Vouchers.sql:44` | covered | `tests/Shop.FunctionalTests/ShopVoucherTests.cs` |
| `platform_finance.backfill_groupbuy_fee_center` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:22` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_finance.capture_groupbuy_fee_center` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:7` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_finance.guard_gl_source_period` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:330` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_finance.post_groupbuy_fees` | 1 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql:176` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_finance.prevent_fee_voucher_change` | 1 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql:121` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_finance.prevent_posted_gl_change` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:212` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |

## 3. 触发器清单

| 触发器 | 定义数 | 来源 → 表 | 覆盖 | 测试 |
| --- | ---: | --- | --- | --- |
| `MemberPointAccount_PlatformPrerequisite` | 1 | `src/Shared/ShopSchema/0041_PlatformMembershipPrerequisite.sql:11` → `dbo.MemberPointAccount` | covered | `tests/Shop.FunctionalTests/ShopPointLotTests.cs` |
| `PaymentAllocationImmutable` | 1 | `src/Shared/ShopSchema/0015_OpenItems.sql:79` → `dbo.PaymentAllocation` | covered | `tests/Shop.FunctionalTests/ShopOpenItemTests.cs` |
| `PaymentAllocationReversalImmutable` | 1 | `src/Shared/ShopSchema/0015_OpenItems.sql:94` → `dbo.PaymentAllocationReversal` | covered | `tests/Shop.FunctionalTests/ShopOpenItemTests.cs` |
| `TR_FundTransaction_AppendOnly` | 1 | `src/Shared/ShopSchema/0009_Funds.sql:51` → `dbo.FundTransaction` | covered | `tests/Shop.FunctionalTests/ShopFundsTests.cs` |
| `TR_PosDayCloseSnapshot_Immutable` | 1 | `src/Shared/ShopSchema/0027_PosShiftClose.sql:25` → `dbo.PosDayCloseSnapshot` | covered | `tests/Shop.FunctionalTests/ShopPosShiftCloseTests.cs` |
| `TR_PosShiftCloseSnapshot_Immutable` | 1 | `src/Shared/ShopSchema/0027_PosShiftClose.sql:23` → `dbo.PosShiftCloseSnapshot` | covered | `tests/Shop.FunctionalTests/ShopPosShiftCloseTests.cs` |
| `TR_ShopCouponGuardIssuance` | 1 | `src/Shared/ShopSchema/0033_CouponIssuanceControl.sql:10` → `dbo.ShopCouponClaimRule` | covered | `tests/Shop.FunctionalTests/ShopTaskCouponTests.cs` |
| `VoucherEntryImmutable` | 1 | `src/Shared/ShopSchema/0014_Vouchers.sql:83` → `dbo.VoucherEntry` | covered | `tests/Shop.FunctionalTests/ShopVoucherTests.cs` |
| `VoucherImmutable` | 1 | `src/Shared/ShopSchema/0014_Vouchers.sql:81` → `dbo.Voucher` | covered | `tests/Shop.FunctionalTests/ShopVoucherTests.cs` |
| `capture_groupbuy_fee_center` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:49` → `platform_finance.fee_voucher` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `chat_message_changed` | 1 | `src/PlatformAdmin.API/Chat.Schema.sql:121` → `dbo.PlatformPrivateMessage` | covered | `tests/PlatformAdmin.UnitTests/ChatTests.cs` |
| `gl_close_voucher_immutable` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:194` → `platform_finance.gl_close_voucher` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `gl_period_archive_immutable` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:188` → `platform_finance.gl_period_archive` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `gl_period_event_immutable` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:191` → `platform_finance.gl_period_event` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `gl_source_period_guard` | 5 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:353` → `platform_finance.gl_voucher`<br>`src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:356` → `platform_finance.fee_voucher`<br>`src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:359` → `platform_finance.operating_expense`<br>`src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:362` → `platform_finance.bill_reversal`<br>`src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:365` → `platform_finance.legacy_receipt_allocation` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `groupbuy_fee_center_immutable` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:53` → `platform_finance.groupbuy_fee_center` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `guard_published_platform_pnl` | 1 | `src/PlatformAdmin.API/Schema.sql:607` → `dbo.platform_pnl_monthly` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `guard_published_platform_pnl_line` | 1 | `src/PlatformAdmin.API/Schema.sql:628` → `dbo.platform_pnl_line` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `investor_package_release_immutable` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:186` → `platform_finance.investor_package_release` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `operating_expense_immutable` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:72` → `platform_finance.operating_expense` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_bank_change_immutable` | 1 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql:135` → `platform_finance.bank_account_change` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_bill_reversal_immutable` | 1 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql:129` → `platform_finance.bill_reversal` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_fee_voucher_immutable` | 1 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql:126` → `platform_finance.fee_voucher` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_gl_voucher_immutable` | 1 | `src/PlatformAdmin.API/PlatformResponsibilityCenters.Schema.sql:222` → `platform_finance.gl_voucher` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_legacy_allocation_immutable` | 1 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql:132` → `platform_finance.legacy_receipt_allocation` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_opening_immutable` | 1 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql:258` → `platform_finance.opening_record` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |
| `platform_reconciliation_export_immutable` | 1 | `src/PlatformAdmin.API/PlatformFeeAccounting.Schema.sql:138` → `platform_finance.reconciliation_export` | covered | `tests/PlatformAdmin.UnitTests/PlatformFinanceContractTests.cs` |

## 4. 防漂移

```powershell
pwsh -NoProfile -File scripts/check-database-objects.ps1
```

检查：

1. 函数唯一名字数、定义数；
2. 触发器名字数、定义数；
3. 清单中的名称与 SQL 完全一致；
4. 源文件 SHA256 与清单一致。

新增或重定义数据库对象时，必须同步更新清单，否则校验失败。

## 5. 首批测试边界

- `inventory_post/reserve/release/consume/expire`：`InventoryPostingTests`
- `inventory_pos_sale`：`ShopPosTests`、`ShopPosConcurrencyTests`
- `voucher_guard` / `voucher_check_balance` / 不可变触发器：`ShopVoucherTests`
- 资金流水 append-only：`ShopFundsTests`
- 收款分配不可变：`ShopOpenItemTests`
- 班次/日结快照不可变：`ShopPosShiftCloseTests`
- 积分：`ShopPointLotTests`
- 平台财务函数/触发器：`PlatformFinanceContractTests` 6 项
