using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed class ShopFinanceAccountingView : ShopAccountingPage
{
    private readonly Picker _section = new() { ItemsSource = new[] { "科目树", "会计期间", "期初余额", "业务映射" }, SelectedIndex = 0, AutomationId = "AccountingSection" };

    public ShopFinanceAccountingView(ShopRegistrationService service, IShopService direct)
        : base(service, direct, "shop-finance-accounting", "财务核算")
    {
        Filters.Children.Add(Field("核算设置", _section));
        _section.SelectedIndexChanged += (_, _) => SetHelpSection(_section.SelectedIndex switch
        {
            0 => "account", 1 => "period", 2 => "opening", 3 => "mapping", _ => null
        });
    }

    protected override void ResetShop()
    {
        base.ResetShop();
        _section.SelectedIndex = 0;
    }

    protected override async Task LoadPageAsync(int pageIndex, CancellationToken ct)
    {
        if (!OpenMonth())
            return;

        switch (_section.SelectedIndex)
        {
            case 0:
                var tree = await Get<ShopAccountingAccountNode[]>(Root + "/accounts/tree", ct);
                ct.ThrowIfCancellationRequested();
                AddHelp(Rows, HelpKeys.Account);
                RenderTree(tree, "");
                
                break;
            case 1:
                var periods = await Get<ShopAccountingPeriod[]>(Root + "/periods", ct);
                ct.ThrowIfCancellationRequested();
                AddHelp(Rows, HelpKeys.Period);
                foreach (var period in periods.Skip(pageIndex * PageSize).Take(PageSize))
                    Rows.Children.Add(Text($"{period.Year:D4}-{period.Month:D2} · {PeriodLabel(period)} · 期初版本 {period.OpeningRevision}"));
                PageResult(pageIndex, periods.Length);
                if (Owner && CanWrite && !periods.Any(period => period.Year == Month.Year && period.Month == Month.Month))
                    Editor.Children.Add(Action($"建立 {Month:yyyy-MM} 期间", "AccountingCreatePeriod", ct => SaveOpening([], 0, ct)));
                else if (!Owner || !CanWrite)
                    AddWriteHelp(Editor, Owner, 13);
                break;
            case 2:
                await LoadOpening(ct);
                break;
            case 3:
                await LoadMappings(pageIndex, ct);
                break;
        }
    }

    private void RenderTree(ShopAccountingAccountNode[] nodes, string indent)
    {
        foreach (var node in nodes)
        {
            var account = node.Account;
            Rows.Children.Add(Text($"{indent}{account.AccountCode}  {account.Name} · {(account.Direction == 1 ? "借" : "贷")}" +
                (account.IsActive ? "" : " · 停用") + (account.Auxiliary is null ? "" : $" · {account.Auxiliary}")));
            RenderTree(node.Children, indent + "　");
        }
    }

    private async Task LoadOpening(CancellationToken ct)
    {
        var opening = await Get<ShopAccountingOpeningBalances>(Root + "/opening-balances" + MonthQuery, ct);
        var accounts = await Get<ShopAccountingAccount[]>(Root + "/accounts", ct);
        ct.ThrowIfCancellationRequested();
        SetHelpPeriod(opening.Period?.Status);
        AddHelp(Rows, HelpKeys.Opening);
        Rows.Children.Add(Heading(PeriodLabel(opening.Period)));
        Rows.Children.Add(Text($"期初版本 {opening.Period?.OpeningRevision ?? 0} · 借 {Money(opening.Lines.Sum(line => line.Debit))} · 贷 {Money(opening.Lines.Sum(line => line.Credit))}"));
        foreach (var line in opening.Lines)
        {
            var account = accounts.FirstOrDefault(row => row.Id == line.AccountId);
            Rows.Children.Add(Text($"{account?.AccountCode} {account?.Name}  借 {Money(line.Debit)}  贷 {Money(line.Credit)}  {line.AuxiliaryKey}  {line.Note}"));
        }
        AddWriteHelp(Editor, Owner, 13);
        if (!Owner || !CanWrite || opening.Period?.Status == 1)
            return;

        var editor = new VerticalStackLayout { Spacing = 8 };
        var lines = new List<JournalLine>();
        void Add(ShopAccountingOpeningLine initial)
        {
            var line = new JournalLine(accounts, false, initial);
            lines.Add(line);
            editor.Children.Add(line.Layout);
            line.Layout.Children.Add(Action("移除此行", "OpeningRemoveLine", _ =>
            {
                lines.Remove(line);
                editor.Children.Remove(line.Layout);
                return Task.CompletedTask;
            }));
        }
        foreach (var line in opening.Lines)
            Add(line);
        Editor.Children.Add(Heading("编辑期初余额"));
        Editor.Children.Add(editor);
        Editor.Children.Add(Action("添加期初行", "OpeningAddLine", _ => { Add(null); return Task.CompletedTask; }));
        Editor.Children.Add(Action("保存整套期初余额", "OpeningSave", async token =>
        {
            var replacement = lines.Select(line => line.Opening()).ToArray();
            if (replacement.Sum(line => line.Debit) != replacement.Sum(line => line.Credit))
                throw new HelpValidationException(HelpKeys.OpeningUnbalanced, "期初余额借贷不平。");
            if (replacement.Length == 0 && opening.Lines.Length > 0 &&
                !await DisplayAlertAsync("清空期初余额", "确认移除当前期间的全部期初行？", "确认", "取消"))
                return;
            token.ThrowIfCancellationRequested();
            await SaveOpening(replacement, opening.Period?.OpeningRevision ?? 0, token);
        }));
    }

    private async Task SaveOpening(ShopAccountingOpeningLine[] lines, long revision, CancellationToken ct)
    {
        var input = new ShopAccountingOpeningUpdate(Month.Year, Month.Month, revision, lines);
        await Post<ShopAccountingOpeningUpdate, ShopAccountingOpeningBalances>(Root + "/opening-balances", input, null, ct);
        ct.ThrowIfCancellationRequested();
        await RefreshAsync(ct);
        Message("期间与期初余额已保存。");
    }

    private async Task LoadMappings(int page, CancellationToken ct)
    {
        var mappings = await Get<ShopAccountMapping[]>(Root + "/mappings" + MonthQuery, ct);
        var period = await ReadPeriod(ct);
        ct.ThrowIfCancellationRequested();
        SetHelpPeriod(period?.Status);
        AddHelp(Rows, HelpKeys.Mapping);
        AddWriteHelp(Editor, Owner, 13);
        Rows.Children.Add(Heading(PeriodLabel(period)));
        foreach (var mapping in mappings.Skip(page * PageSize).Take(PageSize))
        {
            Rows.Children.Add(Text($"{mapping.BusinessEvent} · 借 {mapping.DebitAccountCode} · 贷 {mapping.CreditAccountCode} · 税 {mapping.TaxAccountCode} · {(mapping.IsActive ? "启用" : "停用")}"));
            if (Owner && CanWrite && period?.Status != 1)
                Rows.Children.Add(Action($"编辑 {mapping.BusinessEvent}", "AccountingEditMapping", async token =>
                {
                    RenderMapping(mapping);
                    await ShowDetailAsync(token);
                }));
        }
        PageResult(page, mappings.Length);
    }

    private void RenderMapping(ShopAccountMapping mapping)
    {
        Detail.Children.Clear();
        var debit = new Entry { Text = mapping.DebitAccountCode };
        var credit = new Entry { Text = mapping.CreditAccountCode };
        var tax = new Entry { Text = mapping.TaxAccountCode };
        var auxiliary = new Entry { Text = mapping.Auxiliary };
        var active = new Switch { IsToggled = mapping.IsActive };
        Detail.Children.Add(Heading(mapping.BusinessEvent));
        Detail.Children.Add(Pair(Field("借方科目编码", debit), Field("贷方科目编码", credit)));
        Detail.Children.Add(Pair(Field("税额科目编码", tax), Field("辅助核算", auxiliary)));
        Detail.Children.Add(Field("启用映射", active));
        Detail.Children.Add(Action("保存映射", "AccountingSaveMapping", async ct =>
        {
            var request = new ShopAccountMappingUpdate(Month.Year, Month.Month, mapping.BusinessEvent,
                Clean(debit) ?? throw new FormatException("请输入借方科目编码。"),
                Clean(credit) ?? throw new FormatException("请输入贷方科目编码。"),
                Clean(tax), Clean(auxiliary), active.IsToggled, mapping.Revision);
            await Put<ShopAccountMappingUpdate, ShopAccountMapping>(Root + "/mappings", request, ct);
            ct.ThrowIfCancellationRequested();
            await RefreshAsync(ct);
            Message("映射已保存。");
        }));
    }
}
