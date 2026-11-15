using System.Globalization;
using System.Net;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Help;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public abstract class ShopAccountingPage : ShopFinancePage
{
    protected const string Root = "/accounting";
    protected readonly Entry MonthInput = new() { Placeholder = "YYYY-MM", AutomationId = "AccountingMonth" };
    protected DateOnly Month { get; private set; }
    protected DateOnly End => Month.AddDays(DateTime.DaysInMonth(Month.Year, Month.Month) - 1);
    protected string PeriodPath => $"{Root}/periods/{Month.Year}/{Month.Month}";
    protected string MonthQuery => $"?year={Month.Year}&month={Month.Month}";
    protected bool Owner => Role == "Owner";
    protected bool Staff => Role is "Owner" or "Accountant";

    protected ShopAccountingPage(ShopRegistrationService service, IShopService direct, string section, string title)
        : base(service, direct, section, title)
    {
        Filters.Children.Add(Field("会计期间", MonthInput));
    }

    protected override void ResetShop()
    {
        Filters.IsVisible = false;
        MonthInput.Text = DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    }

    protected bool OpenMonth(bool reports = false)
    {
        Filters.IsVisible = FeatureVersion >= 13 && (Staff || reports && Role == "Viewer");
        if (!Filters.IsVisible)
        {
            Message(FeatureVersion < 13 ? "该店铺尚未启用财务核算。" : "当前角色无权进入此核算页面。");
            AddHelp(Editor, FeatureVersion < 13 ? HelpKeys.FeatureUnavailable : HelpKeys.ReadOnly, includeAction: true);
            return false;
        }

        Month = ParseDate(MonthInput.Text?.Trim() + "-01", "会计期间格式应为 YYYY-MM。");
        return true;
    }

    protected Task<ShopAccountingPeriod> ReadPeriod(CancellationToken ct) => ReadPeriod(Month, ct);

    protected async Task<ShopAccountingPeriod> ReadPeriod(DateOnly month, CancellationToken ct)
    {
        try { return await Get<ShopAccountingPeriod>($"{Root}/periods/{month.Year}/{month.Month}", ct); }
        catch (ShopOperationsRequestException error) when (error.Status == HttpStatusCode.NotFound) { return null; }
    }

    protected static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    protected static DateOnly ParseDate(string value, string message) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw new FormatException(message);
    protected static string Clean(Entry entry) => string.IsNullOrWhiteSpace(entry.Text) ? null : entry.Text.Trim();
    protected static string PeriodLabel(ShopAccountingPeriod period) =>
        period is null ? "期间尚未建立" : period.Status == 0 ? "期间开放" : "期间已结账 · 只读";
    protected static string VoucherStatus(int status) => status switch { 0 => "草稿", 2 => "已红冲", _ => "已过账" };
    protected static string RetryKey(string value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    protected void RenderVoucher(ShopVoucherDetail voucher)
    {
        Detail.Children.Clear();
        var header = voucher.Header;
        Detail.Children.Add(Heading($"{header.VoucherNumber ?? "手工草稿"} · {header.VoucherDate} · {VoucherStatus(header.Status)}"));
        Detail.Children.Add(Text($"{header.SourceType} · {header.SourceId} · {header.Memo}"));
        if (header.IsReversal)
            Detail.Children.Add(Text($"红冲原凭证 ID {header.ReversalOfVoucherId}"));
        Detail.Children.Add(Text($"合计借 {Money(header.TotalDebit)}  贷 {Money(header.TotalCredit)}"));
        foreach (var line in voucher.Lines)
            Detail.Children.Add(Text($"{line.LineNo}  {line.AccountCode}  借 {Money(line.Debit)}  贷 {Money(line.Credit)}  {line.CurrencyCode}  {line.AuxiliaryKey}  {line.Summary}"));
    }

    protected sealed class JournalLine
    {
        private readonly Picker _account = new() { Title = "选择科目" };
        private readonly Entry _debit = new() { Keyboard = Keyboard.Numeric };
        private readonly Entry _credit = new() { Keyboard = Keyboard.Numeric };
        private readonly Entry _aux = new();
        private readonly Entry _note = new();
        private readonly Entry _supplier = new() { Keyboard = Keyboard.Numeric };
        private readonly Entry _customer = new() { Keyboard = Keyboard.Numeric };
        private readonly Entry _product = new() { Keyboard = Keyboard.Numeric };
        private readonly Entry _warehouse = new() { Keyboard = Keyboard.Numeric };

        public JournalLine(ShopAccountingAccount[] accounts, bool voucher, ShopAccountingOpeningLine initial = null)
        {
            var eligible = accounts.Where(row => (row.IsActive && row.IsLeaf) || row.Id == initial?.AccountId).ToArray();
            _account.ItemsSource = eligible.Select(row => $"{row.AccountCode} · {row.Name}").ToArray();
            _account.SelectedIndex = Array.FindIndex(eligible, row => row.Id == initial?.AccountId);
            Accounts = eligible;
            if (initial is not null)
            {
                _debit.Text = initial.Debit.ToString("0.0000", CultureInfo.CurrentCulture);
                _credit.Text = initial.Credit.ToString("0.0000", CultureInfo.CurrentCulture);
                _aux.Text = initial.AuxiliaryKey;
                _note.Text = initial.Note;
            }

            Layout = new VerticalStackLayout
            {
                Spacing = 4,
                Children = { Field("科目", _account), Pair(Field("借方", _debit), Field("贷方", _credit)),
                    Pair(Field("辅助项", _aux), Field("摘要", _note)) }
            };
            if (voucher)
            {
                Layout.Children.Add(Pair(Field("供应商 ID", _supplier), Field("客户 ID", _customer)));
                Layout.Children.Add(Pair(Field("商品 ID", _product), Field("仓库 ID", _warehouse)));
            }
        }

        private ShopAccountingAccount[] Accounts { get; }
        public VerticalStackLayout Layout { get; }
        private ShopAccountingAccount Selected => _account.SelectedIndex >= 0 ? Accounts[_account.SelectedIndex]
            : throw new FormatException("每行都需要选择科目。");

        public ShopAccountingOpeningLine Opening()
        {
            var (debit, credit) = Amounts();
            return new(Selected.Id, debit, credit, Clean(_aux), Clean(_note));
        }

        public ShopVoucherLineInput Voucher()
        {
            var (debit, credit) = Amounts();
            return new(Selected.AccountCode, debit, credit, Id(_supplier), Id(_customer), Id(_product), Id(_warehouse),
                Clean(_aux), Clean(_note));
        }

        private (decimal Debit, decimal Credit) Amounts()
        {
            var debit = Amount(_debit);
            var credit = Amount(_credit);
            if ((debit == 0) == (credit == 0))
                throw new FormatException("每行只能在借方或贷方填写一个正金额。");
            return (debit, credit);
        }

        private static decimal Amount(Entry entry)
        {
            var text = Clean(entry);
            if (text is null)
                return 0;
            if (decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var amount)
                && amount >= 0 && decimal.Round(amount, 4) == amount)
                return amount;
            throw new FormatException("金额应为非负数，且最多四位小数。");
        }

        private static long? Id(Entry entry)
        {
            var text = Clean(entry);
            if (text is null)
                return null;
            if (long.TryParse(text, out var id) && id > 0)
                return id;
            throw new FormatException("辅助对象 ID 应为正整数。");
        }
    }
}
