using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Help;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed class ShopFinancePeriodCloseView : ShopAccountingPage
{
    public ShopFinancePeriodCloseView(ShopRegistrationService service, IShopService direct)
        : base(service, direct, "shop-finance-close", "月结")
    {
    }

    protected override async Task LoadPageAsync(int pageIndex, CancellationToken ct)
    {
        if (!OpenMonth())
            return;
        var period = await ReadPeriod(ct);
        ct.ThrowIfCancellationRequested();
        SetHelpPeriod(period?.Status);
        if (period is null)
        {
            Rows.Children.Add(Text("期间尚未建立。请先在财务核算中建立期间。"));
            AddHelp(Rows, HelpKeys.PeriodMissing, includeAction: true);
            return;
        }
        var status = await Get<ShopPeriodCloseStatus>(PeriodPath + "/close-check", ct);
        ct.ThrowIfCancellationRequested();
        SetHelpPeriod(status.Period.Status);
        AddHelp(Rows, HelpKeys.MonthEnd);
        AddHelp(Rows, HelpKeys.Aging);
        Rows.Children.Add(Heading(PeriodLabel(status.Period)));
        foreach (var check in status.Checks)
            Rows.Children.Add(Text($"{CheckLabel(check.Code)} · {(check.Passed ? "通过" : $"未通过（{check.Count}）")}", "CloseCheck_" + check.Code));
        Rows.Children.Add(Text(Aging("应付", status.PayableAging), "ClosePayable"));
        Rows.Children.Add(Text(Aging("应收", status.ReceivableAging), "CloseReceivable"));
        if (status.Checks.Any(check => (check.Code is "payable_open_items" or "receivable_open_items") && !check.Passed))
            Rows.Children.Add(Text("请先核销应收应付未清项和贷项，再重新检查。"));
        AddWriteHelp(Rows, Owner, 15, allowClosed: true);
        if (!Owner || !CanWrite)
            return;
        if (status.Period.Status == 0)
        {
            var close = Action("结账", "AccountingClose", async token =>
            {
                if (!await DisplayAlertAsync("月结确认", $"确认结账 {Month:yyyy-MM}？结账后期间只读。", "确认结账", "取消"))
                    return;
                token.ThrowIfCancellationRequested();
                await Post<object, ShopAccountingPeriod>(PeriodPath + "/close", null, null, token);
                await RefreshAsync(token);
                Message("期间已结账。");
            });
            close.IsEnabled = status.CanClose;
            Rows.Children.Add(close);
            if (!close.IsEnabled)
                AddHelp(Rows, HelpKeys.PeriodCloseBlocked, includeAction: true);
        }
        else
        {
            var reason = new Entry { AutomationId = "AccountingReopenReason", MaxLength = 500 };
            Rows.Children.Add(Field("重开原因", reason));
            Rows.Children.Add(Action("重开期间", "AccountingReopen", async token =>
            {
                var value = Clean(reason) ?? throw new FormatException("请填写重开原因。");
                if (!await DisplayAlertAsync("期间重开", $"确认重开 {Month:yyyy-MM}？", "确认重开", "取消"))
                    return;
                token.ThrowIfCancellationRequested();
                await Post<ShopPeriodReopenRequest, ShopAccountingPeriod>(PeriodPath + "/reopen", new(value), null, token);
                await RefreshAsync(token);
                Message("期间已重开。");
            }));
        }
    }

    private static string Aging(string title, ShopOpenItemAging aging) =>
        $"{title}账龄截至 {aging.AsOf} · 未到期 {Money(aging.Current)} · 0–30 天 {Money(aging.Days0To30)} · 31–60 天 {Money(aging.Days31To60)} · 61–90 天 {Money(aging.Days61To90)} · 90 天以上 {Money(aging.Over90)} · 贷项 {Money(aging.Credits)} · 合计 {Money(aging.Total)}";

    private static string CheckLabel(string code) => code switch
    {
        "unposted_vouchers" => "无未过账凭证",
        "unbalanced_vouchers" => "凭证借贷平衡",
        "negative_inventory" => "期间末库存无负数",
        "payable_open_items" => "应付未清项和贷项已核销",
        "receivable_open_items" => "应收未清项和贷项已核销",
        "trial_balance" => "试算平衡",
        "prior_period_open" => "前序期间均已结账",
        _ => code
    };
}
