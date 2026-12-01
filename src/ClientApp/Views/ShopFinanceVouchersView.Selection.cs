using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopFinanceVouchersView
{
    private static string SelectionBlocked(ShopVoucherHeader row) =>
        row.Status == 2 || row.IsReversal ? "已红冲或红冲凭证" :
        row.Status != 0 ? "已过账" : row.SourceType != "Manual" ? "非手工草稿" : null;

    private Func<ShopVoucherHeader, CheckBox> RenderVoucherSelection(ShopVoucherHeader[] items, ShopAccountingPeriod period)
    {
        var eligible = items.Where(row => SelectionBlocked(row) is null).ToArray();
        var selected = new HashSet<Guid>();
        var boxes = new List<(Guid Key, CheckBox Box)>();
        var updating = false;
        var count = BusinessPageTypography.Body("");
        var postBlocked = !Staff ? "当前角色无权过账。" :
            !CanWrite ? "店铺处于维护只读模式。" :
            period?.Status != 0 ? "凭证所属期间未开放，不能过账。" : null;
        ShopVoucherHeader[] Snapshot() => eligible.Where(row => selected.Contains(row.VoucherKey)).ToArray();
        var post = Action("批量过账", "VoucherBatchPost", ct => PostSelectedAsync(Snapshot(), ct));
        var export = Action("导出所选", "VoucherExportSelected", ct => ExportSelectedAsync(Snapshot(), ct));
        Button all = null;
        all = Action("全选本页", "VoucherSelectPage", _ =>
        {
            if (selected.Count == eligible.Length)
                selected.Clear();
            else
                selected.UnionWith(eligible.Select(row => row.VoucherKey));
            Synchronize();
            return Task.CompletedTask;
        });
        void Synchronize()
        {
            updating = true;
            foreach (var (key, box) in boxes)
                box.IsChecked = selected.Contains(key);
            updating = false;
            count.Text = $"已选 {selected.Count} 张";
            all.IsEnabled = eligible.Length > 0;
            all.Text = eligible.Length > 0 && selected.Count == eligible.Length ? "取消全选" : "全选本页";
            post.IsEnabled = selected.Count > 0 && postBlocked is null;
            export.IsEnabled = selected.Count > 0;
        }
        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, Children = { all, post, export } };
        Rows.Children.Add(count);
        Rows.Children.Add(actions);
        if (postBlocked is not null)
            Rows.Children.Add(BusinessPageTypography.Body(postBlocked));
        Synchronize();

        return row =>
        {
            var reason = SelectionBlocked(row);
            var box = new CheckBox { IsEnabled = reason is null, AutomationId = $"VoucherSelect{row.Id}" };
            var caption = reason ?? $"选择手工草稿 {row.Id}";
            ToolTipProperties.SetText(box, caption);
            SemanticProperties.SetDescription(box, caption);
            boxes.Add((row.VoucherKey, box));
            box.CheckedChanged += (_, change) =>
            {
                if (updating)
                    return;
                if (change.Value)
                    selected.Add(row.VoucherKey);
                else
                    selected.Remove(row.VoucherKey);
                Synchronize();
            };
            return box;
        };
    }

    private async Task PostSelectedAsync(ShopVoucherHeader[] selected, CancellationToken ct)
    {
        if (selected.Length == 0)
            return;
        if (!await DisplayAlertAsync("批量过账", $"确认过账 {selected.Length} 张凭证？\n{string.Join("\n", selected.Select(SelectionName))}",
            "确认过账", "取消"))
            return;

        ct.ThrowIfCancellationRequested();
        var access = await Get<ShopFinanceRole>("/funds/access", ct);
        var capability = await Get<ShopCapabilitiesDto>("/capabilities", ct);
        if (access.Role is not ("Owner" or "Accountant"))
            throw new FormatException("当前角色无权执行过账。");
        if (capability.WriteMode != 0)
            throw new FormatException("店铺处于维护只读模式，不能过账。");
        if ((await ReadPeriod(ct))?.Status != 0)
            throw new FormatException("凭证所属期间未开放，不能过账。");

        var failures = new List<string>();
        foreach (var row in selected)
        {
            ct.ThrowIfCancellationRequested();
            var path = $"{Root}/vouchers/{row.VoucherKey}/post";
            try
            {
                await Post<object, ShopVoucherDetail>(path, null, RetryKey(path), ct);
            }
            catch (ShopOperationsRequestException error) when (!ct.IsCancellationRequested)
            {
                failures.Add($"{SelectionName(row)} · {error.Message}");
            }
            catch (HttpRequestException) when (!ct.IsCancellationRequested)
            {
                failures.Add($"{SelectionName(row)} · 请求结果未确认，刷新后核对状态再重试。");
            }
        }

        var summary = $"成功 {selected.Length - failures.Count} 张，失败 {failures.Count} 张。";
        await RefreshAsync(ct);
        ct.ThrowIfCancellationRequested();
        Message(summary);
        if (failures.Count != 0)
            Rows.Children.Insert(0, Action("查看批量过账失败原因", "VoucherBatchFailures",
                _ => DisplayAlertAsync(summary, string.Join("\n", failures), "关闭")));
    }

    private static string SelectionName(ShopVoucherHeader row) =>
        row.VoucherNumber ?? $"手工草稿 #{row.Id} · {row.Memo}";

    private async Task ExportSelectedAsync(ShopVoucherHeader[] rows, CancellationToken ct)
    {
        if (rows.Length == 0)
            return;
        using var csv = ShopVoucherSelectionCsv.Create(rows, VoucherSource, VoucherStatus);
        var result = await FileSaver.Default.SaveAsync($"vouchers-{DateTime.Now:yyyyMMdd-HHmm}.csv", csv, ct);
        ct.ThrowIfCancellationRequested();
        if (result.IsSuccessful)
            Message("所选凭证已保存。");
        else if (result.Exception is OperationCanceledException)
            Message("已取消保存");
        else
            throw new FormatException("凭证 CSV 保存失败，请检查目标文件夹。");
    }
}
