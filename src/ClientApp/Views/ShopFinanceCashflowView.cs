using System.Globalization;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Help;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed class ShopFinanceCashflowView : ShopFinancePage
{
    private enum Section { Funds, Settlements, Refunds }
    private readonly Picker _account = new() { Title = "全部账户", AutomationId = "FinanceAccountFilter" };
    private readonly Picker _source = new() { Title = "全部来源", AutomationId = "FinanceSourceFilter" };
    private readonly Picker _channel = new() { ItemsSource = new[] { "全部渠道", "门店零售", "平台订单" }, SelectedIndex = 0, AutomationId = "FinanceFundsChannel" };
    private readonly Picker _difference = new() { AutomationId = "FinanceDifferenceFilter", ItemsSource = new[] { "全部", "未确认", "已确认" } };
    private readonly Entry _from = new() { Placeholder = "yyyy-MM-dd", AutomationId = "FinanceFrom" };
    private readonly Entry _to = new() { Placeholder = "yyyy-MM-dd", AutomationId = "FinanceTo" };
    private readonly Entry _order = new() { Keyboard = Keyboard.Numeric, AutomationId = "FinanceRefundOrder" };
    private readonly VerticalStackLayout _fundFilters;
    private readonly VerticalStackLayout _settlementFilters;
    private readonly VerticalStackLayout _refundFilters;
    private readonly Button _settlements;
    private readonly Button _refunds;
    private readonly Dictionary<string, Guid> _pending = [];
    private Section _active;
    private bool MayPost => CanWrite && Role is ("Owner" or "Cashier");
    private bool MayManage => CanWrite && Role == "Owner";
    private bool MayReconcile => CanWrite && Role is ("Owner" or "Accountant");
    private bool MayReadRefund => FeatureVersion >= 10 && Role is ("Owner" or "Accountant");
    private bool MayReadSettlement => FeatureVersion >= 11 && HasInventory && Role is ("Owner" or "Accountant" or "Cashier");

    public ShopFinanceCashflowView(ShopRegistrationService service, IShopService direct)
        : base(service, direct, "shop-finance-cashflow", "资金流")
    {
        _account.ItemDisplayBinding = new Binding(nameof(ShopFundAccount.Name));
        _source.ItemsSource = new[] { "全部来源", "ManualReceipt", "ManualPayment", "Opening", "Refund", "Settlement", "Adjustment", "PurchasePayment", "PosSale", "PosRefund" };
        _source.SelectedIndex = _difference.SelectedIndex = 0;
        _settlements = Action("平台结算", "FinanceSettlements", ct => SelectAsync(Section.Settlements, ct));
        _refunds = Action("退款对账", "FinanceRefunds", ct => SelectAsync(Section.Refunds, ct));
        _fundFilters = new VerticalStackLayout { Spacing = 5,
            Children = { Pair(Field("账户", _account), Field("流水来源", _source)), Field("流水渠道", _channel),
                Pair(Field("开始日期（UTC）", _from), Field("结束日期（不含，UTC）", _to)) } };
        _settlementFilters = new VerticalStackLayout { Children = { Field("差异状态", _difference) } };
        _refundFilters = new VerticalStackLayout { Children = { Field("订单编号（内部 ID）", _order) } };
        Filters.Children.Add(new HorizontalStackLayout { Spacing = 8,
            Children = { Action("账户和流水", "FinanceFunds", ct => SelectAsync(Section.Funds, ct)), _settlements, _refunds } });
        Filters.Children.Add(_fundFilters);
        Filters.Children.Add(_settlementFilters);
        Filters.Children.Add(_refundFilters);
        UpdateFilters();
    }

    protected override void ResetShop()
    {
        _active = Section.Funds;
        _pending.Clear();
        _account.ItemsSource = null;
        _source.SelectedIndex = _difference.SelectedIndex = 0;
        _channel.SelectedIndex = 0;
        _from.Text = _to.Text = _order.Text = "";
        UpdateFilters();
    }

    private async Task SelectAsync(Section section, CancellationToken ct)
    {
        _active = section;
        await RefreshAsync(ct);
    }

    private void UpdateFilters()
    {
        _settlements.IsVisible = MayReadSettlement;
        _refunds.IsVisible = MayReadRefund;
        _fundFilters.IsVisible = _active == Section.Funds;
        _settlementFilters.IsVisible = _active == Section.Settlements;
        _refundFilters.IsVisible = _active == Section.Refunds;
    }

    protected override async Task LoadPageAsync(int page, CancellationToken ct)
    {
        UpdateFilters();
        SetHelpSection(_active switch { Section.Settlements => "difference", Section.Refunds => "refunds", _ => null });
        switch (_active)
        {
            case Section.Funds:
                await LoadFundsAsync(page, ct);
                break;
            case Section.Settlements when MayReadSettlement:
                AddHelp(Editor, HelpKeys.Difference);
                AddWriteHelp(Editor, Role is "Owner" or "Accountant", 11);
                await LoadSettlementsAsync(page, ct);
                break;
            case Section.Refunds when MayReadRefund:
                AddHelp(Editor, HelpKeys.Refunds);
                if (long.TryParse(_order.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var order) && order > 0)
                    await LoadRefundAsync($"/refunds/orders/{order}", ct);
                else
                    Message("可按订单编号查询，也可从退款流水打开关联明细。");
                break;
            default:
                Message("当前角色或店铺状态无法打开此对账页面。");
                break;
        }
    }

    private async Task LoadFundsAsync(int page, CancellationToken ct)
    {
        var selected = (_account.SelectedItem as ShopFundAccount)?.Id ?? 0;
        var accounts = await Get<ShopFundAccount[]>("/funds/accounts", ct);
        var range = Param("from", _from.Text) + Param("to", _to.Text);
        var account = selected > 0 && accounts.Any(row => row.Id == selected) ? Param("accountId", Number(selected)) : "";
        var balances = await Get<ShopFundBalance[]>("/funds/balances?view=finance" + range + account, ct);
        var data = await Get<ShopFundTransactionPage>("/funds/transactions" + Paging(page) + range + account
            + Param("sourceType", _source.SelectedIndex > 0 ? _source.SelectedItem as string : null)
            + Param("channel", _channel.SelectedIndex switch { 1 => "InStore", 2 => "Platform", _ => null }), ct);
        ct.ThrowIfCancellationRequested();
        var choices = new[] { new ShopFundAccount(0, Guid.Empty, "全部账户", 0, null, null, "CNY", false, false, 0) }.Concat(accounts).ToArray();
        _account.ItemsSource = choices;
        _account.SelectedItem = choices.FirstOrDefault(row => row.Id == selected) ?? choices[0];

        AddHelp(Editor, HelpKeys.Allocation);
        AddHelp(Editor, HelpKeys.TermSettlement);
        AddWriteHelp(Editor, Role is "Owner" or "Cashier", 9);
        if (CanWrite && Role is "Owner" or "Cashier" && !accounts.Any(row => row.IsActive))
            Editor.Children.Add(Text("没有启用的资金账户。请店主先检查账户状态，再登记收付款。"));
        if (MayManage)
            Editor.Children.Add(Action("新增账户", "FinanceCreateAccount", _ => { EditAccount(null); return Task.CompletedTask; }));
        if (MayPost && accounts.Any(row => row.IsActive))
        {
            var enabled = accounts.Where(row => row.IsActive).ToArray();
            var buttons = new HorizontalStackLayout { Spacing = 8 };
            buttons.Children.Add(Action("登记收款", "FinanceReceipt", _ => { EditPosting(true, enabled, selected); return Task.CompletedTask; }));
            buttons.Children.Add(Action("登记付款", "FinancePayment", _ => { EditPosting(false, enabled, selected); return Task.CompletedTask; }));
            Editor.Children.Add(buttons);
        }

        Rows.Children.Add(Heading("账户与余额 · CNY"));
        if (!HasInventory)
            Rows.Children.Add(Text("库存尚未交割，结算和毛利暂不可用；资金账户和流水可正常查看。"));
        foreach (var balance in balances)
        {
            var row = balance.Account;
            Rows.Children.Add(Text($"{row.Name} · {(row.IsActive ? "启用" : "停用")} · 期初 {Money(balance.Opening)} · 收 {Money(balance.Receipts)} · 付 {Money(balance.Payments)} · 期末 {Money(balance.Closing)}",
                $"FinanceBalance{row.Id}"));
            if (MayManage)
            {
                var actions = new HorizontalStackLayout { Spacing = 7 };
                actions.Children.Add(Action("编辑账户", $"FinanceEditAccount{row.Id}", _ => { EditAccount(row); return Task.CompletedTask; }));
                actions.Children.Add(Action(row.IsActive ? "停用账户" : "启用账户", $"FinanceToggleAccount{row.Id}", async token =>
                {
                    await Post<ShopFundAccountToggle, ShopFundAccount>($"/funds/accounts/{row.Id}/toggle",
                        new(row.RowVersion, !row.IsActive), null, token);
                    await RefreshAsync(token);
                    Message("账户状态已更新。");
                }));
                Rows.Children.Add(actions);
            }
        }

        Rows.Children.Add(Heading("资金流水"));
        foreach (var row in data.Items)
        {
            var name = accounts.FirstOrDefault(item => item.Id == row.AccountId)?.Name ?? $"账户 {row.AccountId}";
            Rows.Children.Add(Text($"{row.OccurredOnUtc:yyyy-MM-dd HH:mm} UTC · {name} · {SourceName(row.SourceType)} · {(row.Direction == 1 ? "收" : "付")} {Money(row.Amount)} · 过账时余额 {Money(row.BalanceAfter)}"
                + (row.Overdrawn ? " · 透支" : ""), $"FinanceTransaction{row.Id}"));
            if (row.SourceType == "Refund" && MayReadRefund)
                Rows.Children.Add(Action("查看退款与订单", $"FinanceRefundLink{row.Id}", token => LoadRefundAsync($"/refunds/{row.SourceId:D}", token)));
            if (row.SourceType == "Settlement" && MayReadSettlement)
                Rows.Children.Add(Action("查看结算", $"FinanceSettlementLink{row.Id}", token => ShowSettlementAsync(row.SourceId, token)));
        }
        PageResult(page, data.Total);
    }

    private void EditAccount(ShopFundAccount account)
    {
        Detail.Children.Clear();
        Editor.Children.Clear();
        var name = new Entry { Text = account?.Name, AutomationId = "FinanceAccountName" };
        var kind = new Picker { ItemsSource = new[] { "现金", "银行", "平台钱包", "其他" }, SelectedIndex = account?.Kind ?? 0, AutomationId = "FinanceAccountKind" };
        var bank = new Entry { Text = account?.BankName, AutomationId = "FinanceBankName" };
        var number = new Entry { IsPassword = true, AutomationId = "FinanceBankNumber" };
        var isDefault = new Switch { IsToggled = account?.IsDefault == true, AutomationId = "FinanceAccountDefault" };
        Editor.Children.Add(Heading(account is null ? "新增资金账户" : "编辑资金账户"));
        Editor.Children.Add(Field("账户名称", name));
        Editor.Children.Add(Field("账户类型", kind));
        Editor.Children.Add(Field("银行名称（可选）", bank));
        Editor.Children.Add(Field("账号（可选，留空保留原账号）", number));
        Editor.Children.Add(Field("默认账户", isDefault));
        var accountKey = Guid.NewGuid();
        Editor.Children.Add(Action("保存账户", "FinanceSaveAccount", async ct =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || kind.SelectedIndex < 0)
                throw new FormatException("请填写账户名称和类型。");
            if (account is null)
                await Post<ShopFundAccountCreate, ShopFundAccount>("/funds/accounts",
                    new(accountKey, name.Text, kind.SelectedIndex, bank.Text, number.Text, isDefault.IsToggled), null, ct);
            else
                await Put<ShopFundAccountUpdate, ShopFundAccount>("/funds/accounts",
                    new(account.Id, account.RowVersion, name.Text, kind.SelectedIndex, bank.Text, number.Text, isDefault.IsToggled), ct);
            await RefreshAsync(ct);
            Message("账户已保存。");
        }));
    }

    private void EditPosting(bool receipt, ShopFundAccount[] accounts, long selected)
    {
        Editor.Children.Clear();
        Detail.Children.Clear();
        var account = new Picker { ItemsSource = accounts, AutomationId = "FinancePostingAccount" };
        account.ItemDisplayBinding = new Binding(nameof(ShopFundAccount.Name));
        account.SelectedItem = accounts.FirstOrDefault(row => row.Id == selected) ?? accounts[0];
        var amount = new Entry { Keyboard = Keyboard.Numeric, AutomationId = "FinancePostingAmount" };
        var source = new Picker { ItemsSource = new[] { "手工登记", "期初" }, SelectedIndex = 0, AutomationId = "FinancePostingSource" };
        var remark = new Entry { AutomationId = "FinancePostingRemark" };
        Editor.Children.Add(Heading(receipt ? "登记收款" : "登记付款"));
        Editor.Children.Add(Field("资金账户", account));
        Editor.Children.Add(Field("金额（CNY，最多四位小数）", amount));
        Editor.Children.Add(Field("来源", source));
        Editor.Children.Add(Field("备注", remark));
        Editor.Children.Add(Action("提交过账", "FinancePostSubmit", async ct =>
        {
            if (account.SelectedItem is not ShopFundAccount fund
                || !decimal.TryParse(amount.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                || value <= 0 || decimal.Round(value, 4) != value)
                throw new FormatException("请选择账户并输入正金额，最多四位小数。");
            var route = receipt ? "/funds/receipts" : "/funds/payments";
            var payload = new ShopFundPost(Guid.Empty, fund.Id, value, source.SelectedIndex == 1 ? "Opening" : null,
                Remark: remark.Text?.Trim());
            var fingerprint = route + ShopRegistrationService.OperationFingerprint(payload);
            if (!_pending.TryGetValue(fingerprint, out var key))
                _pending.Add(fingerprint, key = Guid.NewGuid());
            var result = await Post<ShopFundPost, ShopFundTransaction>(route, payload with { TransactionKey = key }, key.ToString("D"), ct);
            ct.ThrowIfCancellationRequested();
            _pending.Remove(fingerprint);
            await RefreshAsync(ct);
            Message(result.Overdrawn ? $"付款已过账 · 透支 · 余额 {Money(result.BalanceAfter)}" : "资金流水已过账。");
        }));
    }

    private async Task LoadSettlementsAsync(int page, CancellationToken ct)
    {
        var data = await Get<ShopSettlementPage>("/settlements" + Paging(page)
            + Param("differenceStatus", _difference.SelectedIndex > 0 ? Number(_difference.SelectedIndex - 1) : null), ct);
        ct.ThrowIfCancellationRequested();
        Rows.Children.Add(Heading("平台结算 · 应结 / 实结 / 差异"));
        foreach (var row in data.Items)
        {
            Rows.Children.Add(Text($"订单 {row.OrderId} · {row.PeriodStart ?? "—"} 至 {row.PeriodEnd ?? "—"} · {DifferenceLabel(row)}"));
            Rows.Children.Add(Action($"应结 {Money(row.ExpectedAmount)} · 实结 {Money(row.ActualAmount)} · 差异 {Money(row.DifferenceAmount)}",
                $"FinanceSettlement{row.OrderId}", token => ShowSettlementAsync(row.SettlementKey, token)));
        }
        PageResult(page, data.Total);
    }

    private async Task ShowSettlementAsync(Guid key, CancellationToken ct)
    {
        var detail = await Get<ShopSettlementDetail>($"/settlements/{key:D}", ct);
        ct.ThrowIfCancellationRequested();
        Detail.Children.Clear();
        var row = detail.Settlement;
        Detail.Children.Add(Heading($"结算明细 · 订单 {row.OrderId}"));
        Detail.Children.Add(Text($"毛额 {Money(row.GrossAmount)} − 佣金 {Money(row.PlatformFee)} − 退款 {Money(row.RefundAmount)} = 应结 {Money(row.ExpectedAmount)}"));
        Detail.Children.Add(Text($"实结 {Money(row.ActualAmount)} · 差异 {Money(row.DifferenceAmount)} · {DifferenceLabel(row)} · 流水 {row.FundTransactionId?.ToString() ?? "—"}", "FinanceSettlementTotals"));
        Detail.Children.Add(Text($"本地确认收款 {MoneyOrMissing(detail.ConfirmedOrderPayment)} · 退款已过账 {Money(detail.PostedOrderRefunds)}"));
        if (row.DifferenceStatus == 1)
            Detail.Children.Add(Text($"处理说明：{row.Note} · 确认时间 {row.ResolvedOnUtc:yyyy-MM-dd HH:mm} UTC", "FinanceSettlementAudit"));
        if (MayReadRefund && detail.PostedOrderRefunds > 0)
            Detail.Children.Add(Action("查看订单退款", "FinanceSettlementRefundLink", token => LoadRefundAsync($"/refunds/orders/{row.OrderId}", token)));
        if (MayReconcile && row.DifferenceStatus == 0)
        {
            var type = new Picker { ItemsSource = new[] { "补单", "扣款", "挂账" }, SelectedIndex = 0, AutomationId = "FinanceDifferenceType" };
            var note = new Entry { AutomationId = "FinanceDifferenceNote" };
            Detail.Children.Add(Field("处理方式", type));
            Detail.Children.Add(Field("差异处理说明", note));
            Detail.Children.Add(Action("确认差异", "FinanceResolveDifference", async token =>
            {
                if (string.IsNullOrWhiteSpace(note.Text))
                    throw new FormatException("请填写差异处理说明。");
                var codes = new[] { "Supplement", "Deduction", "OnHold" };
                await Post<ShopSettlementResolution, ShopSettlementSummary>($"/settlements/{key:D}/difference/resolve",
                    new(codes[type.SelectedIndex], note.Text), null, token);
                await RefreshAsync(token);
                await ShowSettlementAsync(key, token);
                Message("差异已确认，金额保持原值。");
            }));
        }
        foreach (var collection in detail.CashCollections)
        {
            Detail.Children.Add(Text($"线下收款 {Money(collection.Amount)} · {CollectionLabel(collection.ReconciliationStatus)}"));
            if (MayReconcile && collection.ReconciliationStatus is 0 or 1)
            {
                var status = new Picker { ItemsSource = new[] { "匹配", "异常确认" }, SelectedIndex = 0, AutomationId = "FinanceCashCollectionStatus" };
                var note = new Entry { AutomationId = "FinanceCashCollectionNote" };
                Detail.Children.Add(Field("对账结果", status));
                Detail.Children.Add(Field("线下对账说明（保存于审计）", note));
                Detail.Children.Add(Action("确认线下收款", $"FinanceCashCollection{collection.CollectionKey:N}", async token =>
                {
                    if (string.IsNullOrWhiteSpace(note.Text))
                        throw new FormatException("请填写线下对账说明。");
                    await Post<ShopSettlementCollectionResolution, ShopSettlementCollection>(
                        $"/settlements/cash-collections/{collection.CollectionKey:D}/reconcile",
                        new(status.SelectedIndex + 2, note.Text), null, token);
                    await ShowSettlementAsync(key, token);
                    Message("线下收款已确认。");
                }));
            }
        }
        await ShowDetailAsync(ct);
    }

    private async Task LoadRefundAsync(string path, CancellationToken ct)
    {
        var result = await Get<ShopRefundAccount>(path, ct);
        ct.ThrowIfCancellationRequested();
        Detail.Children.Clear();
        Detail.Children.Add(Heading($"退款对账 · 订单 {result.OrderId}"));
        var status = result.RefundedAmount == 0 ? "尚无退款" :
            result.RefundedAmount == result.PaidAmount ? "全额退款" : "部分退款";
        Detail.Children.Add(Text($"已付 {Money(result.PaidAmount)} · 已退 {Money(result.RefundedAmount)} · {status} · 预收余额 {Money(result.PrepaidAmount)}", "FinanceRefundTotals"));
        Detail.Children.Add(Text($"应收 {Money(result.ReceivableAmount)} · 退货冲减 {Money(result.ReceivableRefunded)} · 已核销 {Money(result.ReceivableSettled)}"));
        foreach (var refund in result.Refunds)
            Detail.Children.Add(Text($"{refund.OccurredOnUtc:yyyy-MM-dd HH:mm} UTC · 退货单 {refund.SalesReturnId?.ToString() ?? "未发货退款"} · 流水 {refund.FundTransactionId} · 退款 {Money(refund.Amount)} · 应收 {Money(refund.ReceivableAmount)} · 预收 {Money(refund.PrepaidAmount)}"));
        await ShowDetailAsync(ct);
    }

    private static string SourceName(string source) => source switch
    {
        "ManualReceipt" => "手工收款", "ManualPayment" => "手工付款", "Opening" => "期初", "Refund" => "退款",
        "Settlement" => "平台结算", "Adjustment" => "冲销", "PurchasePayment" => "采购付款", _ => source
    };

    private static string DifferenceLabel(ShopSettlementSummary row) => row.SettlementStatus == 0 ? "待到账" :
        row.DifferenceStatus == 0 ? "未确认差异" : row.DifferenceType switch
        { "Supplement" => "补单", "Deduction" => "扣款", "OnHold" => "挂账", _ => "已匹配" };

    private static string CollectionLabel(int status) => status switch
    { 1 => "待核实", 2 => "已匹配", 3 => "异常已确认", _ => "未对账" };
}
