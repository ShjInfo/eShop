using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Help;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopFinanceVouchersView : ShopAccountingPage
{
    private readonly ShopRegistrationService _voucherAi;
    private readonly Entry _source = new() { Placeholder = "来源类型", AutomationId = "VoucherSource" };
    private readonly Picker _status = new() { ItemsSource = new[] { "全部", "草稿", "已过账", "已红冲" }, SelectedIndex = 0, AutomationId = "VoucherStatus" };
    private string _draftFingerprint;
    private Guid _draftKey;

    public ShopFinanceVouchersView(ShopRegistrationService service, IShopService direct)
        : base(service, direct, "shop-finance-vouchers", "会计凭证")
    {
        _voucherAi = service;
        Filters.Children.Add(Pair(Field("凭证状态", _status), Field("来源类型", _source)));
    }

    protected override void ResetShop()
    {
        _closeCorrectionAi?.Invoke();_closeCorrectionAi=null;
        base.ResetShop();
        _source.Text = "";
        _status.SelectedIndex = 0;
        _draftFingerprint = null;
        _draftKey = Guid.Empty;
    }

    protected override async Task LoadPageAsync(int pageIndex, CancellationToken ct)
    {
        if (!OpenMonth())
            return;

        var period = await ReadPeriod(ct);
        var path = Root + "/vouchers" + Paging(pageIndex) + Param("from", Iso(Month)) + Param("to", Iso(End)) +
            Param("sourceType", Clean(_source)) + Param("status", _status.SelectedIndex > 0 ? Number(_status.SelectedIndex - 1) : null);
        var result = await Get<ShopVoucherPage>(path, ct);
        ct.ThrowIfCancellationRequested();
        SetHelpPeriod(period?.Status);
        AddHelp(Rows, HelpKeys.DebitCredit);
        AddWriteHelp(Editor, Staff, 14);
        Rows.Children.Add(Heading(PeriodLabel(period)));
        if (CanWrite && period?.Status != 1)
            Editor.Children.Add(Action("录入手工草稿", "VoucherNewDraft", ShowDraftAsync));

        foreach (var row in result.Items)
            Rows.Children.Add(Action($"{row.VoucherNumber ?? "草稿"} · {row.VoucherDate} · {VoucherSource(row.SourceType)} · {VoucherStatus(row.Status)} · {Money(row.TotalDebit)}", "VoucherOpen", async token =>
            {
                var voucher = await Get<ShopVoucherDetail>($"{Root}/vouchers/{row.VoucherKey}", token);
                token.ThrowIfCancellationRequested();
                RenderVoucher(voucher);
                await AddCorrectionActionsAsync(voucher,token);
                if (CanWrite)
                    await AddVoucherActionsAsync(voucher.Header, token);
                await ShowDetailAsync(token);
            }));
        PageResult(pageIndex, result.Total);
    }

    private async Task ShowDraftAsync(CancellationToken ct)
    {
        var accounts = await Get<ShopAccountingAccount[]>(Root + "/accounts", ct);
        ct.ThrowIfCancellationRequested();
        Detail.Children.Clear();
        var date = new DatePicker { Date = Month.ToDateTime(TimeOnly.MinValue), MinimumDate = Month.ToDateTime(TimeOnly.MinValue), MaximumDate = End.ToDateTime(TimeOnly.MinValue) };
        var memo = new Entry { AutomationId = "VoucherDraftMemo" };
        var rows = new VerticalStackLayout { Spacing = 8 };
        var lines = new List<JournalLine>();
        void Add()
        {
            var line = new JournalLine(accounts, true);
            lines.Add(line);
            rows.Children.Add(line.Layout);
            line.Layout.Children.Add(Action("移除此行", "VoucherRemoveLine", _ =>
            {
                lines.Remove(line);
                rows.Children.Remove(line.Layout);
                return Task.CompletedTask;
            }));
        }
        Add();
        Add();
        Detail.Children.Add(Heading("手工凭证草稿"));
        Detail.Children.Add(Pair(Field("凭证日期", date), Field("备注", memo)));
        AddHelp(Detail, HelpKeys.VoucherDate);
        AddHelp(Detail, HelpKeys.Auxiliary);
        Detail.Children.Add(rows);
        Detail.Children.Add(Action("添加凭证行", "VoucherAddLine", _ => { Add(); return Task.CompletedTask; }));
        Detail.Children.Add(Action("保存草稿", "VoucherSaveDraft", async token =>
        {
            var entries = lines.Select(line => line.Voucher()).ToArray();
            if (entries.Length < 2 || entries.Sum(line => line.Debit) != entries.Sum(line => line.Credit))
                throw new HelpValidationException(HelpKeys.VoucherUnbalanced, "凭证借贷不平，至少需要两行，且借贷合计应相等。");
            if (date.Date is not DateTime voucherDate)
                throw new FormatException("请选择凭证日期。");
            var input = new ShopVoucherDraft(Guid.Empty, DateOnly.FromDateTime(voucherDate), entries, Clean(memo));
            var fingerprint = ShopRegistrationService.OperationFingerprint(input);
            if (_draftFingerprint != fingerprint)
            {
                _draftFingerprint = fingerprint;
                _draftKey = Guid.NewGuid();
            }
            await Post<ShopVoucherDraft, ShopVoucherDetail>(Root + "/vouchers", input with { VoucherKey = _draftKey }, null, token);
            token.ThrowIfCancellationRequested();
            _draftFingerprint = null;
            await RefreshAsync(token);
            Message("草稿已保存。");
        }));
        await ShowDetailAsync(ct);
    }

    private async Task AddVoucherActionsAsync(ShopVoucherHeader header, CancellationToken ct)
    {
        var path = $"{Root}/vouchers/{header.VoucherKey}";
        if (header.Status == 0 && (await ReadPeriod(ct))?.Status == 0)
        {
            ct.ThrowIfCancellationRequested();
            Detail.Children.Add(Action("过账凭证", "VoucherPost", async token =>
            {
                if (!await DisplayAlertAsync("凭证过账", "确认过账当前草稿？", "确认过账", "取消"))
                    return;
                token.ThrowIfCancellationRequested();
                await Post<object, ShopVoucherDetail>(path + "/post", null, RetryKey(path + "/post"), token);
                await RefreshAsync(token);
                Message("凭证已过账。");
            }));
        }
        else if (header.Status == 1 && !header.IsReversal)
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            if (ParseDate(header.VoucherDate, "凭证日期无效。") > today)
                return;
            var current = await ReadPeriod(today, ct);
            ct.ThrowIfCancellationRequested();
            if (current?.Status == 1)
            {
                Detail.Children.Add(Text("当前会计期间已结账，暂不能生成红冲凭证。"));
                return;
            }

            Detail.Children.Add(Text($"红冲凭证将记入当前期间 {today:yyyy-MM}。"));
            var reason = new Entry { AutomationId = "VoucherReverseReason", MaxLength = 400 };
            Detail.Children.Add(Field("红冲原因", reason));
            Detail.Children.Add(Action("红冲凭证", "VoucherReverse", async token =>
            {
                var value = Clean(reason) ?? throw new FormatException("请填写红冲原因。");
                if (!await DisplayAlertAsync("红冲凭证", "确认生成红冲凭证？", "确认红冲", "取消"))
                    return;
                token.ThrowIfCancellationRequested();
                var reversal = await Post<ShopVoucherReversal, ShopVoucherDetail>(path + "/reverse", new(value),
                    RetryKey(path + "/reverse:" + value), token);
                await RefreshAsync(token);
                token.ThrowIfCancellationRequested();
                RenderVoucher(reversal);
                Message($"红冲凭证 {reversal.Header.VoucherNumber} 已生成。");
                await ShowDetailAsync(token);
            }));
        }
    }
}
