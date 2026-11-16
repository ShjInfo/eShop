using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private readonly PosStockCache _stockCache = new(Path.Combine(FileSystem.AppDataDirectory, "PosStockCache"));
    private readonly VerticalStackLayout _stockPanel = new() { Spacing = 4 };
    private readonly VerticalStackLayout _reviewPanel = new() { Spacing = 4 };
    private bool _usingStockCache;

    private void AddStockPanels()
    {
        Editor.Children.Add(_stockPanel);
        Editor.Children.Add(_reviewPanel);
        if (Role == "Owner")
            Editor.Children.Add(WriteAction("设置低库存阈值", "PosSetStockThreshold", SetStockThresholdAsync));
    }

    private async Task<IReadOnlyList<PosSaleInput>> OutstandingCashAsync(CancellationToken ct)
    {
        var direct = CurrentOperationsShop.Direct;
        var queued = await _cashQueue.ReadAsync(_saleScope, direct, ct);
        var review = await _cashQueue.ReadReviewsAsync(_saleScope, direct, ct);
        return queued.Concat(review).ToArray();
    }

    private async Task EnsureOfflineStockAsync(PosSaleLine[] lines, CancellationToken ct)
    {
        var terminal = SelectedTerminal ?? throw new FormatException("请先选择已同步的终端。");
        var outstanding = await OutstandingCashAsync(ct);
        if (!await _stockCache.CoversAsync(_saleScope, CurrentOperationsShop.Direct, terminal.Id, lines, outstanding, ct))
            throw new FormatException("离线库存缓存不足或缺失。缓存可能过期，请减少数量或联网刷新后收款。");
    }

    private async Task DebitStockCacheAsync(PosSaleInput sale, CancellationToken ct)
    {
        if (FeatureVersion < 29 || SelectedTerminal is not { } terminal || _shift?.Id != sale.ShiftId)
            return;
        await _stockCache.DebitAsync(_saleScope, CurrentOperationsShop.Direct, terminal.Id, sale.Lines, ct);
    }

    private bool IsStockConflict(ShopOperationsRequestException error) => FeatureVersion >= 29 &&
        error.Status == System.Net.HttpStatusCode.Conflict && error.ProblemType == "insufficient_stock";

    private async Task RefreshStockPanelsAsync(CancellationToken ct)
    {
        if (FeatureVersion < 29 || SelectedTerminal is not { } terminal) return;
        _stockPanel.Children.Clear();
        try
        {
            var rows = await Get<PosLowStock[]>($"/pos/terminals/{terminal.Id}/low-stock", ct);
            ct.ThrowIfCancellationRequested();
            if (rows.Length > 0)
            {
                _stockPanel.Children.Add(Heading("低库存提醒"));
                foreach (var row in rows)
                    _stockPanel.Children.Add(Text($"{row.Name} · 可用 {row.Available:0.####} / 阈值 {row.ReorderPoint:0.####} · #{row.ProductId}", "PosLowStock"));
            }
        }
        catch (Exception error) when (IsTemporary(error, ct) || error is ShopOperationsRequestException)
        {
            _stockPanel.Children.Add(Text("暂无法刷新低库存提醒。"));
        }
        await RefreshReviewPanelAsync(ct);
    }

    private async Task SetStockThresholdAsync(CancellationToken ct)
    {
        var terminal = SelectedTerminal ?? throw new FormatException("请先选择终端。");
        var product = await DisplayPromptAsync("设置低库存阈值", "输入商品编号。", keyboard: Keyboard.Numeric);
        if (product is null) return;
        var id = Positive(product, "商品编号");
        var value = await DisplayPromptAsync("设置低库存阈值", "可用量低于阈值时提醒。输入 0 关闭。", keyboard: Keyboard.Numeric);
        if (value is null) return;
        var threshold = Amount(value, "低库存阈值");
        var key = OperationKey("threshold", $"{terminal.Id}|{id}|{threshold}");
        await Put<PosReorderPoint, PosLowStock>($"/pos/terminals/{terminal.Id}/products/{id}/reorder-point",
            new(threshold), ct, key.ToString("N"));
        _pending.Remove("threshold");
        await RefreshStockPanelsAsync(ct);
        Message("低库存阈值已保存。");
    }

    private async Task RefreshReviewPanelAsync(CancellationToken ct)
    {
        if (FeatureVersion < 29 || _saleScope is null) return;
        var orders = await _cashQueue.ReadReviewsAsync(_saleScope, CurrentOperationsShop.Direct, ct);
        ct.ThrowIfCancellationRequested();
        _reviewPanel.Children.Clear();
        if (orders.Count == 0) return;
        _reviewPanel.Children.Add(Heading($"库存待核对 · {orders.Count} 笔现金单"));
        foreach (var sale in orders)
        {
            var productLines = string.Join("、", sale.Lines.Select(line => $"商品 #{line.ProductId} × {line.Quantity:0.####}"));
            var shortKey = sale.SaleKey.ToString("N")[..8];
            _reviewPanel.Children.Add(Text($"库存不足 · {shortKey} · 班次 #{sale.ShiftId} · 实收 {Money(sale.Tender.Received)}\n{productLines}", "PosStockReview"));
            _reviewPanel.Children.Add(Pair(
                WriteAction("库存核对后重试", "PosRetryStockReview", token => RetryStockReviewAsync(sale, token)),
                Action("已退现金", "PosReturnReviewCash", token => ReturnReviewCashAsync(sale, token))));
        }
    }

    private async Task RetryStockReviewAsync(PosSaleInput sale, CancellationToken ct)
    {
        try
        {
            var receipt = await SendSaleAsync(sale, ct);
            _cashQueue.CompleteReview(sale, CurrentOperationsShop.Direct);
            await DebitStockCacheAsync(sale, ct);
            ShowReceipt(receipt);
            await RefreshStockPanelsAsync(ct);
            Message("待核对现金单已入账。");
        }
        catch (ShopOperationsRequestException error) when (!ct.IsCancellationRequested && IsStockConflict(error))
        {
            Message("库存仍不足，现金单继续保留在待核对列表。");
        }
    }

    private async Task ReturnReviewCashAsync(PosSaleInput sale, CancellationToken ct)
    {
        var returned = sale.ExpectedAmount ?? sale.Tender.Received;
        if (!await DisplayAlertAsync("确认实际退还现金", $"请先核对并退还实际净收 {Money(returned)}。确认后此单停止补传。",
            "已退还", "取消")) return;
        ct.ThrowIfCancellationRequested();
        _cashQueue.RecordReturnedCash(sale, CurrentOperationsShop.Direct);
        await RefreshReviewPanelAsync(ct);
        Message("已保留退还现金记录。若需改单，请按实际商品和收款重新开单。");
    }
}
