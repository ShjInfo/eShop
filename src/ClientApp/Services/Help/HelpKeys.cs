namespace eShop.ClientApp.Services.Help;

public static class HelpKeys
{
    public const string General = "general";
    public const string Cashflow = "shop-finance-cashflow";
    public const string Analysis = "shop-finance-analysis";
    public const string Accounting = "shop-finance-accounting";
    public const string Vouchers = "shop-finance-vouchers";
    public const string Reports = "shop-finance-reports";
    public const string Close = "shop-finance-close";
    public const string Receiving = "shop-purchases/receiving";
    public const string PurchaseReturns = "shop-purchases/returns";
    public const string Stocktake = "shop-inventory-reports/stocktake";
    public const string Transfer = "shop-inventory-reports/transfer";
    public const string Opening = Accounting + "/opening";
    public const string Period = Accounting + "/period";
    public const string Account = Accounting + "/account";
    public const string Mapping = Accounting + "/mapping";
    public const string DebitCredit = Vouchers + "/debit-credit";
    public const string VoucherDate = Vouchers + "/date";
    public const string Auxiliary = Vouchers + "/auxiliary";
    public const string Allocation = Cashflow + "/allocation";
    public const string Aging = Cashflow + "/aging";
    public const string Difference = Cashflow + "/difference";
    public const string GrossProfit = Analysis + "/gross-profit";
    public const string RoleOwner = "role/Owner";
    public const string RoleAccountant = "role/Accountant";
    public const string RoleViewer = "role/Viewer";
    public const string RoleCashier = "role/Cashier";
    public const string RolePurchaser = "role/Purchaser";
    public const string RoleWarehouse = "role/Warehouse";
    public const string CloseOrReopen = Close + "/owner";
    public const string ReadOnly = "state/read-only";
    public const string FeatureUnavailable = "state/feature-unavailable";
    public const string PeriodMissing = "state/period-missing";

    public const string OpeningUnbalanced = "opening_unbalanced";
    public const string VoucherUnbalanced = "voucher_unbalanced";
    public const string PeriodClosed = "period_closed";
    public const string PeriodCloseBlocked = "period_close_blocked";
    public const string OverAllocation = "over_allocation";
    public const string RefundReturnRequired = "refund_return_required";
    public const string MappingInactive = "account_mapping_inactive";
    public const string WritePaused = "shop_write_paused";
    public const string InventoryNotEnabled = "inventory_not_enabled";
    public const string UntrustedRefund = "untrusted_refund";
    public const string UntrustedSettlement = "untrusted_settlement";
    public const string Untrusted = "untrusted_*";
    public const string Validation = "validation_error";
    public const string Conflict = "http_409";
    public const string Unavailable = "http_503";
}
