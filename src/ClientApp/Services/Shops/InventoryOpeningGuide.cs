using eShop.Shop.API;

namespace eShop.ClientApp.Services.Shops;

internal static class InventoryOpeningGuide
{
    internal static string? OpeningDateIssue(DateOnly date,bool hasFinance) => hasFinance&&date.Day!=1
        ?$"当前期初日期为 {date:yyyy-MM-dd}。本店包含财务期初，请在第一步点击“使用所选月份的1日”，将建账日期核对为 {date.Year:0000}-{date.Month:00}-01 后再继续。这里只提示，不会自动修改日期或启用本店。"
        :null;
    internal static readonly string[] Steps =
    [
        "审核通过后店主进入本店开店向导，确认建账月份的1日与期初仓库；默认显示主仓库。",
        "录入实存数量和进货成本，可保存草稿稍后继续；空白表示尚未盘点，0表示实际为零。",
        "核对待处理订单：仍需发货选保留预留，不再履约选忽略，已发货选已发货，并填写原因。",
        "按账户核对现金、银行及其他资金余额；全部为0也要明确确认，不重复累计系统已有余额。",
        "核对客户和供应商欠款、预收预付，补录系统外的原单据；区分押金、欠费、预付费用及已结清历史费用。",
        "先保存草稿并试算，确认库存、资金、往来及净资产无重复且平衡，再由店主单独确认启用。",
        "启用后恢复正常营业，执行库存对账并留存库存与财务期初记录，再进入POS配置终端与开班。"
    ];

    internal static bool CanApply(ShopCapabilitiesDto state, ShopOpeningResult preview, bool acknowledged) =>
        state is { Role: "Owner", InventoryEnabled: false, WriteMode: 1 } &&
        preview is { DryRun: true, UnreviewedOrderCount: 0 } && acknowledged;
}
