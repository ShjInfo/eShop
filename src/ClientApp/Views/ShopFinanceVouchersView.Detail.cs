using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopFinanceVouchersView
{
    private void RenderVoucherWithLedger(ShopVoucherDetail voucher)
    {
        var ledger = new VerticalStackLayout { Spacing = 7, IsVisible = false, AutomationId = "VoucherLedgerPanel" };
        RenderVoucher(voucher, ledgerEntry: line =>
        {
            Button button = null;
            button = Action("明细账", $"VoucherLedger{line.LineNo}", ct => OpenLedgerAsync(voucher.Header, line, button, ledger, ct));
            button.FontSize = BusinessPageTypography.CaptionSize;
            button.Padding = new Thickness(5, 4);
            return button;
        });
        Detail.Children.Add(ledger);
    }

    private async Task OpenLedgerAsync(ShopVoucherHeader voucher, ShopVoucherEntry line, View origin,
        VerticalStackLayout panel, CancellationToken ct)
    {
        var date = ParseDate(voucher.VoucherDate, "凭证日期无效。");
        var from = new DateOnly(date.Year, date.Month, 1);
        var to = from.AddDays(DateTime.DaysInMonth(from.Year, from.Month) - 1);
        var path = Root + "/ledger?pageIndex=0&pageSize=100" + Param("accountId", Number(line.AccountId)) +
            Param("from", Iso(from)) + Param("to", Iso(to));
        panel.Children.Clear();
        panel.IsVisible = false;
        var ledger = await Get<ShopLedgerPage>(path, ct);
        ct.ThrowIfCancellationRequested();
        panel.Children.Add(BusinessPageTypography.Section($"{line.AccountCode} {line.AccountName} · {from:yyyy-MM} 明细账"));
        panel.Children.Add(Action("关闭明细账", "VoucherLedgerClose", async token =>
        {
            panel.IsVisible = false;
            panel.Children.Clear();
            token.ThrowIfCancellationRequested();
            await ScrollToPageContentAsync(origin);
        }));
        if (ledger.Total > ledger.Items.Length)
            panel.Children.Add(BusinessPageTypography.Body($"共 {ledger.Total} 行，此处显示前 100 行。请到财务报表的明细账缩小日期范围。"));
        if (ledger.Items.Length == 0)
            panel.Children.Add(BusinessPageTypography.Body("此科目在凭证所属月份没有已过账分录。"));
        foreach (var row in ledger.Items)
        {
            var item = new VerticalStackLayout { Spacing = 3 };
            item.Children.Add(BusinessPageTypography.Body($"{row.VoucherDate} · {row.VoucherNumber}"));
            item.Children.Add(BusinessPageTypography.Body(string.IsNullOrWhiteSpace(row.Summary) ? "摘要未填写" : row.Summary));
            item.Children.Add(BusinessPageTypography.Body($"借 {Money(row.Debit)}　贷 {Money(row.Credit)}　余额 {Money(row.Balance)}"));
            panel.Children.Add(new Border { Padding = 8, Content = item });
        }
        panel.IsVisible = true;
        await ScrollToPageContentAsync(panel);
    }

    private async Task AddPrintAndCopyActionsAsync(ShopVoucherDetail voucher, CancellationToken ct)
    {
        var path = $"{Root}/vouchers/{voucher.Header.VoucherKey}/print.pdf";
        var printStatus = BusinessPageTypography.Body("", "VoucherPrintStatus");
        printStatus.IsVisible = false;
        var print = Action("打印／预览 PDF", "VoucherPreviewPdf", async token =>
        {
            printStatus.IsVisible = false;
            try
            {
                var bytes = await DownloadPos(path, token);
                await using var content = new MemoryStream(bytes);
                await OpenFinancePdfAsync(content, "凭证预览", token);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                printStatus.Text = "凭证 PDF 暂时无法生成，请重试。";
                printStatus.IsVisible = true;
            }
        });
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { print } };
        Detail.Children.Insert(1, actions);
        Detail.Children.Insert(2, printStatus);

        var today = DateTime.UtcNow.AddHours(8).Date;
        var target = new DateOnly(today.Year, today.Month, 1);
        var reason = CopyBlocked(Staff, CanWrite, Staff && CanWrite ? await ReadPeriod(target, ct) : null);
        var seed = VoucherEntrySeed.FromDetail(voucher);
        reason ??= seed.AmountBlockReason();
        if (reason is null)
            reason = seed.AccountBlockReason(await Get<ShopAccountingAccount[]>(Root + "/accounts", ct));
        ct.ThrowIfCancellationRequested();
        var copyStatus = BusinessPageTypography.Body(reason ?? "", "VoucherCopyStatus");
        copyStatus.IsVisible = reason is not null;
        void ShowCopyBlock(string message)
        {
            copyStatus.Text = message;
            copyStatus.IsVisible = true;
        }
        var copy = Action("复制为新凭证", "VoucherCopy", async token =>
        {
            var capabilities = await Get<ShopCapabilitiesDto>("/capabilities", token);
            var access = await Get<ShopFinanceRole>("/funds/access", token);
            var period = await ReadPeriod(target, token);
            token.ThrowIfCancellationRequested();
            var blocked = CopyBlocked(access.Role is "Owner" or "Accountant", capabilities.WriteMode == 0, period);
            if (blocked is not null)
            {
                ShowCopyBlock(blocked);
                return;
            }
            await ShowVoucherEntryAsync(token, seed, target, ShowCopyBlock);
        });
        copy.IsEnabled = reason is null;
        actions.Children.Add(copy);
        Detail.Children.Insert(3, copyStatus);
    }

    private static string CopyBlocked(bool staff, bool writeMode, ShopAccountingPeriod period) =>
        !staff ? "当前角色无权复制为新凭证。" : !writeMode ? "店铺处于维护只读模式，暂不能复制为新凭证。" :
        period?.Status == 1 ? "当前会计期间已结账，暂不能复制为新凭证。" :
        period?.Status != 0 ? "当前会计期间尚未开放，暂不能复制为新凭证。" : null;
}
