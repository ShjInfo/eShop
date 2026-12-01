using System.Globalization;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Views;

internal static class PlatformOpeningEditor
{
    internal static string StatusText(PlatformOpeningStatus status, bool includeSubject = false)
    {
        var text = status.Record switch
        {
            { Confirmed: true } => "已确认财务期初",
            null => "财务期初待办理",
            _ => "财务期初草稿待确认"
        };
        return includeSubject ? $"{text} · {status.LegalName ?? "平台签约主体待确认"}" : text;
    }

    internal static View Create(PlatformOpeningStatus status, DateTime today, Func<PlatformOpeningInput, Task> submit)
    {
        var record = status.Record;
        var content = new VerticalStackLayout { Spacing = 8 };
        content.Add(BusinessPageTypography.Body(StatusText(status)));
        if (record is not null)
        {
            var (debit, credit) = TrialBalance(record.Cash, record.Bank, record.Receivable, record.MerchantPayable,
                record.OtherAssets, record.OtherLiabilities, record.Equity);
            content.Add(BusinessPageTypography.Body(
                $"开账日期 {record.OpeningDate:yyyy-MM-dd} · 版本 {record.Revision}"));
            content.Add(BusinessPageTypography.Body(
                $"借方 {Format(debit)} 元 · 贷方 {Format(credit)} 元 · 差额 {Format(debit - credit)} 元"));
        }
        if (record?.Confirmed == true)
        {
            content.Add(FieldsSummary(record));
            return content;
        }
        if (string.IsNullOrWhiteSpace(status.LegalName))
        {
            content.Add(BusinessPageTypography.Body("先完成第 1 步确认签约主体，再办理财务期初。"));
            return content;
        }

        var form = new VerticalStackLayout { Spacing = 8, IsVisible = record is not null };
        var toggle = Button(record is null ? "填写开账日期和余额" : "继续填写期初草稿");
        toggle.Clicked += (_, _) => form.IsVisible = !form.IsVisible;
        content.Add(toggle);
        content.Add(form);
        var date = new DatePicker { MinimumDate = new(2000, 1, 1), MaximumDate = today,
            Date = record?.OpeningDate ?? today, FontSize = BusinessPageTypography.BodySize };
        form.Add(BusinessPageTypography.Section("从哪一天开始记账？"));
        form.Add(date);
        form.Add(BusinessPageTypography.Section("开账当天开始时，各项余额是多少？"));
        form.Add(BusinessPageTypography.Body(
            $"已登记收费应收净额 {Format(status.HistoricalFeeReceivable)} 元，已登记收费收款 {Format(status.RegisteredFeeReceipts)} 元。银行余额请核对流水，无余额的项目填 0。"));
        var fields = Fields(record);
        var amounts = new Entry[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            form.Add(BusinessPageTypography.Body(field.Name));
            amounts[i] = new Entry { Text = field.Value?.ToString("0.00", CultureInfo.InvariantCulture),
                Keyboard = i == fields.Length - 1 ? Keyboard.Default : Keyboard.Numeric,
                FontSize = BusinessPageTypography.BodySize };
            SemanticProperties.SetDescription(amounts[i], field.Name);
            form.Add(amounts[i]);
        }
        form.Add(BusinessPageTypography.Section("资产是否等于负债加权益？"));
        form.Add(BusinessPageTypography.Body("可先保存草稿并查看差额。正式确认后记录不能覆盖。"));
        var error = BusinessPageTypography.Body("");
        form.Add(error);
        var draft = Button("保存草稿");
        var confirm = Button("确认财务期初");
        form.Add(new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { draft, confirm } });
        draft.Clicked += async (_, _) => await SubmitAsync(false);
        confirm.Clicked += async (_, _) => await SubmitAsync(true);
        return content;

        async Task SubmitAsync(bool confirmed)
        {
            var values = new decimal[amounts.Length];
            for (var i = 0; i < amounts.Length; i++)
            {
                if (TryReadAmount(amounts[i].Text, i == amounts.Length - 1, out values[i])) continue;
                error.Text = $"请核对{fields[i].Name}，金额最多两位小数。";
                return;
            }
            if (date.Date is not { } openingDate) { error.Text = "请选择开账日期。"; return; }
            var (debit, credit) = TrialBalance(values[0], values[1], values[2], values[3], values[4], values[5], values[6]);
            if (confirmed && debit != credit)
            {
                error.Text = $"试算差额 {Format(debit - credit)} 元，请核对后确认。";
                return;
            }
            error.Text = "";
            await submit(new(record?.Revision ?? 0, DateOnly.FromDateTime(openingDate), values[0], values[1], values[2],
                values[3], values[4], values[5], values[6], confirmed));
        }
    }

    internal static (decimal Debit, decimal Credit) TrialBalance(decimal cash, decimal bank, decimal receivable,
        decimal payable, decimal assets, decimal liabilities, decimal equity) =>
        (cash + bank + receivable + assets + Math.Max(-equity, 0), payable + liabilities + Math.Max(equity, 0));

    internal static bool TryReadAmount(string text, bool allowNegative, out decimal amount)
    {
        var style = NumberStyles.AllowDecimalPoint | (allowNegative ? NumberStyles.AllowLeadingSign : NumberStyles.None);
        text = text?.Trim();
        return (decimal.TryParse(text, style, CultureInfo.CurrentCulture, out amount) ||
                decimal.TryParse(text, style, CultureInfo.InvariantCulture, out amount)) &&
               Math.Abs(amount) < 100000000000000000000m && decimal.Round(amount, 2) == amount;
    }

    private static View FieldsSummary(PlatformOpeningRecord record)
    {
        var values = Fields(record).Select(field => $"{field.Name} {Format(field.Value.GetValueOrDefault())} 元");
        return BusinessPageTypography.Body(string.Join(" · ", values));
    }

    private static (string Name, decimal? Value)[] Fields(PlatformOpeningRecord record) =>
        [("现金", record?.Cash), ("银行", record?.Bank), ("应收费用", record?.Receivable),
         ("应付商家结算款", record?.MerchantPayable), ("其他资产", record?.OtherAssets),
         ("其他负债", record?.OtherLiabilities), ("期初权益（可为负）", record?.Equity)];

    private static string Format(decimal amount) => amount.ToString("N2", CultureInfo.InvariantCulture);
    private static Button Button(string text) => new()
    {
        Text = text, FontSize = BusinessPageTypography.BodySize, MinimumHeightRequest = 44,
        HorizontalOptions = LayoutOptions.Start, Margin = new Thickness(0, 0, 8, 4)
    };
}
