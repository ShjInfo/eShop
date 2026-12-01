using System.Globalization;
using System.Net;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public abstract partial class ShopAccountingPage : ShopFinancePage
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

    protected bool OpenMonth(bool reports = false, bool requireMonth = true)
    {
        Filters.IsVisible = FeatureVersion >= 13 && (Staff || reports && Role == "Viewer");
        if (!Filters.IsVisible)
        {
            Message(FeatureVersion < 13 ? "该店铺尚未启用财务核算。" : "当前角色无权进入此核算页面。");
            AddHelp(Editor, FeatureVersion < 13 ? HelpKeys.FeatureUnavailable : HelpKeys.ReadOnly, includeAction: true);
            return false;
        }

        if (requireMonth)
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
    protected static string VoucherSource(string source) => source switch
    {
        "Manual" => "手工凭证", "ManualReceipt" => "手工收款", "ManualPayment" => "手工付款",
        "Opening" => "期初", "Adjustment" => "冲销", "AccountCorrection" => "科目审计更正",
        "PurchasePayment" => "采购付款", "GoodsReceipt" or "PurchaseReceipt" => "采购入库", "PurchaseReturn" => "采购退货",
        "SalesDelivery" or "SalesShipment" => "销售出库", "SalesReturn" => "销售退货", "Refund" => "退款",
        "Settlement" => "平台结算", "PosSale" => "收银销售", "PosRefund" => "收银退款",
        "InventoryAdjustment" => "库存调整", "Stocktake" or "InventoryCount" => "库存盘点",
        "StockTransfer" => "库存调拨", "CostAdjustment" => "成本调整",
        _ => source
    };
    private static string VoucherAuxiliary(string key) =>
        key?.StartsWith("fund:", StringComparison.Ordinal) == true
            ? $"资金账户编号：{key[5..]}" : string.IsNullOrWhiteSpace(key) ? "" : $"辅助项：{key}";
    protected static string RetryKey(string value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    protected static VerticalStackLayout AccountingField(string label, View input)
    {
        switch (input)
        {
            case Entry entry: entry.FontSize = BusinessPageTypography.BodySize; break;
            case Picker picker: picker.FontSize = BusinessPageTypography.BodySize; break;
            case DatePicker date: date.FontSize = BusinessPageTypography.BodySize; break;
            case Button button: button.FontSize = BusinessPageTypography.BodySize; break;
        }
        SemanticProperties.SetDescription(input, label);
        return new VerticalStackLayout { Spacing = 2, Children = { BusinessPageTypography.Body(label), input } };
    }

    protected static async Task OpenFinancePdfAsync(Stream pdf, string title, CancellationToken ct)
    {
        var signature = new byte[5];
        await pdf.ReadExactlyAsync(signature, ct);
        if (!signature.AsSpan().SequenceEqual("%PDF-"u8))
            throw new InvalidDataException("PDF 文件格式无效。");
        var path = Path.Combine(FileSystem.CacheDirectory, $"finance-{Guid.NewGuid():N}.pdf");
        await using (var file = File.Create(path))
        {
            await file.WriteAsync(signature, ct);
            await pdf.CopyToAsync(file, ct);
        }
        ct.ThrowIfCancellationRequested();
        if (!await Launcher.Default.OpenAsync(new OpenFileRequest(title, new ReadOnlyFile(path, "application/pdf"))))
            throw new IOException("系统无法打开 PDF。");
    }

    protected void RenderVoucher(ShopVoucherDetail voucher, bool compactFinding = false,
        Func<ShopVoucherEntry, View> ledgerEntry = null)
    {
        Detail.Children.Clear();
        var header = voucher.Header;
        Detail.Children.Add(BusinessPageTypography.Title($"{header.VoucherNumber ?? "手工草稿"} · {header.VoucherDate} · {VoucherStatus(header.Status)}"));
        var facts = new VerticalStackLayout { Spacing = 6 };
        facts.Children.Add(BusinessPageTypography.Body($"凭证来源：{VoucherSource(header.SourceType)} · 记账日期：{header.VoucherDate}"));
        if (voucher.FundSource is {} source)
        {
            var business = header.SourceType == "ManualReceipt" ? "收款" : header.SourceType == "ManualPayment" ? "付款" : "资金业务";
            facts.Children.Add(BusinessPageTypography.Body($"{business}说明：{(string.IsNullOrWhiteSpace(source.Remark) ? "原单未填写" : source.Remark)}"));
            facts.Children.Add(BusinessPageTypography.Body($"{business}发生时间：{VoucherTime(source.OccurredOnUtc)}"));
            facts.Children.Add(BusinessPageTypography.Body($"原单录入时间：{VoucherTime(source.CreatedOnUtc)}"));
            facts.Children.Add(BusinessPageTypography.Body($"资金账户：{source.AccountName}（编号 {source.AccountId}） · 资金流水编号：{source.Id}"));
        }
        else if (header.SourceType == "ManualReceipt")
            facts.Children.Add(BusinessPageTypography.Body("收款原单信息暂缺：未查到关联资金流水，无法确认收款说明及发生时间。"));
        else
        {
            facts.Children.Add(BusinessPageTypography.Body($"业务说明：{(string.IsNullOrWhiteSpace(header.Memo) ? "原凭证未填写" : header.Memo)}"));
            facts.Children.Add(BusinessPageTypography.Body("业务发生时间：原单未提供具体时分秒，请结合记账日期和原单核对。"));
        }
        facts.Children.Add(BusinessPageTypography.Body($"凭证过账时间：{(header.PostedOnUtc is null ? "尚未过账" : VoucherTime(header.PostedOnUtc))}"));
        if (!string.IsNullOrWhiteSpace(header.Memo)) facts.Children.Add(BusinessPageTypography.Body($"凭证备注：{header.Memo}"));
        facts.Children.Add(BusinessPageTypography.Body($"来源标识：{header.SourceId}"));
        Detail.Children.Add(new Border { Padding = 12, Stroke = Color.FromArgb("#CBD5E1"), Content = facts,
            AutomationId = "VoucherSourceFacts" });
        Detail.Children.Add(VoucherDocuments(voucher));
        if (voucher.Finding is {} finding)
        {
            var body = new VerticalStackLayout { Spacing = 7 };
            body.Children.Add(BusinessPageTypography.Section(finding.Title));
            var explanation=new VerticalStackLayout {Spacing=7,IsVisible=!compactFinding};
            explanation.Children.Add(BusinessPageTypography.Body($"发现依据：{finding.Evidence}"));
            explanation.Children.Add(BusinessPageTypography.Body($"问题说明：{finding.Explanation}"));
            explanation.Children.Add(BusinessPageTypography.Body($"处理建议：{finding.NextStep}"));
            if(compactFinding)
            {
                var toggle=new Button {Text="ⓘ 问题依据与处理建议",AutomationId="VoucherCorrectionFindingHelp",FontSize=12,HorizontalOptions=LayoutOptions.Start};
                toggle.Clicked+=(_,_)=>explanation.IsVisible=!explanation.IsVisible;body.Children.Add(toggle);
            }
            body.Children.Add(explanation);
            Detail.Children.Add(new Border { Padding = 14, Stroke = Color.FromArgb("#F59E0B"),
                BackgroundColor = Color.FromArgb("#FFFBEB"), Content = body, AutomationId = "VoucherFinding" });
        }
        if (header.IsReversal)
            Detail.Children.Add(BusinessPageTypography.Body($"红冲原凭证 ID {header.ReversalOfVoucherId}"));
        Detail.Children.Add(BusinessPageTypography.Section("T 型分录 · 左借右贷"));
        Detail.Children.Add(BusinessPageTypography.Body("仅展示本张凭证的发生额，不代表账户累计余额。"));
        Detail.Children.Add(VoucherTAccounts(voucher.Lines, ledgerEntry));
        Detail.Children.Add(BusinessPageTypography.Body($"凭证合计  借方 {Money(header.TotalDebit)}  ·  贷方 {Money(header.TotalCredit)}"));
    }

    private static string VoucherTime(DateTime? value) => value is {} time
        ? $"{DateTime.SpecifyKind(time, DateTimeKind.Utc).AddHours(8):yyyy-MM-dd HH:mm:ss}（北京时间）" : "未记录";

    private View VoucherDocuments(ShopVoucherDetail voucher)
    {
        var documents = voucher.Documents ?? [];
        var panel = new VerticalStackLayout { Spacing = 6 };
        Border container = null;
        panel.Children.Add(BusinessPageTypography.Section($"原单资料（{documents.Length}份）"));
        if (documents.Length == 0) panel.Children.Add(BusinessPageTypography.Body("未附原单资料。历史单据不会自动生成或借用其他单据的图片。"));
        foreach (var document in documents)
        {
            panel.Children.Add(BusinessPageTypography.Body($"{document.FileName} · {(document.ContentType == "application/pdf" ? "PDF" : "图片")} · {document.Length / 1024d:N1} KB · 附于 {VoucherTime(document.CreatedOnUtc)}"));
            panel.Children.Add(Action(document.ContentType == "application/pdf" ? "打开原单 PDF" : "查看原单图片",
                $"VoucherDocument{document.DocumentKey:N}", async ct =>
                {
                    var shop = CurrentOperationsShop;
                    var file = await Get<ShopVoucherDocumentUpload>($"{Root}/vouchers/{voucher.Header.VoucherKey}/documents/{document.DocumentKey}", ct);
                    ct.ThrowIfCancellationRequested();
                    if (CurrentOperationsShop != shop) return;
                    if (file.ContentType == "application/pdf")
                    {
                        var path = Path.Combine(FileSystem.CacheDirectory, $"voucher-{file.DocumentKey:N}.pdf");
                        await File.WriteAllBytesAsync(path, file.Data, ct);
                        ct.ThrowIfCancellationRequested();
                        await Launcher.Default.OpenAsync(new OpenFileRequest(file.FileName, new ReadOnlyFile(path)));
                    }
                    else ShowVoucherImage(file, ct);
                }));
        }
        if (Staff && CurrentHelpContext.WriteMode != 2 && documents.Length < 5)
        {
            panel.Children.Add(Action("补充原单图片／PDF", "VoucherDocumentAttach", async ct =>
            {
                var shop = CurrentOperationsShop;
                var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择本凭证的原单资料（PNG、JPEG、PDF，最多2 MB）" });
                if (file is null) return;
                ct.ThrowIfCancellationRequested();
                if (CurrentOperationsShop != shop) return;
                await using var input = await file.OpenReadAsync();
                using var output = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    if (output.Length + read > 2097152) throw new FormatException("原单文件最多2 MB，请压缩或拆分后再选。");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                var bytes = output.ToArray();
                var mime = bytes.Length >= 8 && bytes.AsSpan(0,8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) ? "image/png"
                    : bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255 ? "image/jpeg"
                    : bytes.Length >= 5 && bytes.AsSpan(0,5).SequenceEqual("%PDF-"u8) ? "application/pdf" : null;
                if (mime is null) throw new FormatException("仅支持 PNG、JPEG 图片或 PDF 原单。");
                ct.ThrowIfCancellationRequested();
                if (CurrentOperationsShop != shop) return;
                await Post<ShopVoucherDocumentUpload, ShopVoucherDocument>($"{Root}/vouchers/{voucher.Header.VoucherKey}/documents",
                    new(Guid.NewGuid(), file.FileName, mime, bytes), null, ct);
                ct.ThrowIfCancellationRequested();
                var updated = await Get<ShopVoucherDetail>($"{Root}/vouchers/{voucher.Header.VoucherKey}", ct);
                ct.ThrowIfCancellationRequested();
                if (CurrentOperationsShop != shop) return;
                var index = Detail.Children.IndexOf(container);
                if (index >= 0) Detail.Children[index] = VoucherDocuments(updated);
                Message("原单资料已保存在本店数据库，未改变分录、资金或期初状态。");
            }));
            panel.Children.Add(BusinessPageTypography.Body("每张凭证最多5份，每份最多2 MB；仅补充证据，不改变原账。"));
        }
        container = new Border { Content = panel, Padding = 12, Stroke = Color.FromArgb("#CBD5E1"), AutomationId = "VoucherDocuments" };
        return container;
    }

    private void ShowVoucherImage(ShopVoucherDocumentUpload file, CancellationToken ct)
    {
        var overlay = new Grid { BackgroundColor = Color.FromArgb("#EEFFFFFF"), Padding = 16,
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Star) }, RowSpacing = 10 };
        var close = new Button { Text = "关闭原单图片", HorizontalOptions = LayoutOptions.End };
        close.Clicked += (_, _) => PageSurface.Children.Remove(overlay);
        overlay.Add(close);
        overlay.Add(new Label { Text = file.FileName, FontAttributes = FontAttributes.Bold }, 0, 1);
        overlay.Add(new Image { Source = ImageSource.FromStream(() => new MemoryStream(file.Data, false)), Aspect = Aspect.AspectFit }, 0, 2);
        PageSurface.Children.Add(overlay);
        _ = CloseWhenScopeEndsAsync();
        async Task CloseWhenScopeEndsAsync()
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { await MainThread.InvokeOnMainThreadAsync(() => PageSurface.Children.Remove(overlay)); }
        }
    }

    private View VoucherTAccounts(ShopVoucherEntry[] lines, Func<ShopVoucherEntry, View> ledgerEntry)
    {
        var cards = lines.GroupBy(line => (line.AccountId, line.CurrencyCode))
            .Select(group => VoucherTAccount(group.ToArray(), ledgerEntry)).ToArray();
        var layout = new Grid { ColumnSpacing = 16, RowSpacing = 16, AutomationId = "VoucherTAccounts" };
        var columns = 0;
        void Arrange(int count)
        {
            if (columns == count) return;
            columns = count;
            layout.ColumnDefinitions.Clear();
            for (var i = 0; i < count; i++) layout.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            layout.RowDefinitions.Clear();
            for (var i = 0; i < (cards.Length + count - 1) / count; i++)
                layout.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var i = 0; i < cards.Length; i++)
            {
                Grid.SetRow(cards[i], i / count);
                Grid.SetColumn(cards[i], i % count);
            }
        }
        foreach (var card in cards) layout.Children.Add(card);
        Arrange(1);
        layout.SizeChanged += (_, _) => Arrange(layout.Width >= 760 ? 2 : 1);
        return layout;
    }

    private View VoucherTAccount(ShopVoucherEntry[] lines, Func<ShopVoucherEntry, View> ledgerEntry)
    {
        var account = lines[0];
        var ink = Color.FromArgb("#334155");
        var body = new VerticalStackLayout { Spacing = 0 };
        body.Children.Add(new Label { Text = $"{account.AccountCode}  {account.AccountName}", FontSize = BusinessPageTypography.SectionSize,
            FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 5) });
        body.Children.Add(new Label { Text = account.CurrencyCode == "CNY" ? "人民币 · 元" : account.CurrencyCode,
            FontSize = BusinessPageTypography.CaptionSize, TextColor = Color.FromArgb("#64748B"), HorizontalTextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10) });
        body.Children.Add(new BoxView { HeightRequest = 2, Color = ink });
        var table = new Grid { ColumnDefinitions = { new(GridLength.Star), new(new GridLength(1)), new(GridLength.Star) },
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto) } };
        table.Add(new BoxView { Color = ink, WidthRequest = 1 }, 1, 0);
        table.SetRowSpan(table.Children[0], 3);
        foreach (var debit in new[] { true, false })
        {
            var column = debit ? 0 : 2;
            table.Add(new Label { Text = debit ? "借方" : "贷方", FontSize = BusinessPageTypography.BodySize, FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.Center, Margin = new Thickness(10, 10) }, column, 0);
            var entries = new VerticalStackLayout { Spacing = 9, Padding = new Thickness(12, 0, 12, 12), MinimumHeightRequest = 68 };
            foreach (var line in lines.Where(line => debit ? line.Debit != 0 : line.Credit != 0))
            {
                entries.Children.Add(new Label { Text = $"{Money(debit ? line.Debit : line.Credit)}",
                    FontSize = BusinessPageTypography.BodySize, HorizontalTextAlignment = TextAlignment.End });
                var note = string.Join(" · ", new[] { $"分录 {line.LineNo}", VoucherAuxiliary(line.AuxiliaryKey), line.Summary }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                entries.Children.Add(new Label { Text = note, FontSize = BusinessPageTypography.CaptionSize, TextColor = Color.FromArgb("#64748B") });
                if (ledgerEntry is not null)
                    entries.Children.Add(ledgerEntry(line));
            }
            if (entries.Children.Count == 0)
                entries.Children.Add(new Label { Text = "—", TextColor = Color.FromArgb("#94A3B8"), HorizontalTextAlignment = TextAlignment.Center });
            table.Add(entries, column, 1);
            var total = new VerticalStackLayout { Padding = 10, Spacing = 5 };
            total.Children.Add(new BoxView { HeightRequest = 1, Color = Color.FromArgb("#CBD5E1") });
            total.Children.Add(new Label { Text = $"合计 {Money(lines.Sum(line => debit ? line.Debit : line.Credit))}",
                FontSize = BusinessPageTypography.BodySize, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.End });
            table.Add(total, column, 2);
        }
        body.Children.Add(table);
        return new Border { Content = body, Padding = 14, Stroke = Color.FromArgb("#CBD5E1"),
            BackgroundColor = Color.FromArgb("#F8FAFC"), VerticalOptions = LayoutOptions.Start };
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

        public JournalLine(ShopAccountingAccount[] accounts, bool voucher, ShopAccountingOpeningLine initial = null,
            Func<string,View,View> field = null)
        {
            field ??= (label,input) => Field(label,input);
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
                Children = { field("科目", _account), Pair(field("借方", _debit), field("贷方", _credit)),
                    Pair(field("辅助项", _aux), field("摘要", _note)) }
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
