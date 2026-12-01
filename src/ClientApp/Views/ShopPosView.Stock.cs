using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private readonly PosStockCache _stockCache = new(Path.Combine(FileSystem.AppDataDirectory, "PosStockCache"));
    private readonly VerticalStackLayout _stockPanel = new() { Spacing = 4 };
    private bool _usingStockCache;
    private bool _stockCacheUnavailable;
    private readonly Label _posStockStatus = new() {IsVisible=false};

    private void AddStockPanels(VerticalStackLayout target)
    {
        target.Children.Add(_stockPanel);
        if (Role == "Owner")
            target.Children.Add(WriteAction("设置低库存阈值", "PosSetStockThreshold", SetStockThresholdAsync));
    }

    private async Task<IReadOnlyList<PosSaleInput>> OutstandingCashAsync(CancellationToken ct)
    {
        var rows = await ReadQueueAsync(ct);
        if (rows.Any(row => row.Entry is null))
            throw new FormatException("有现金单校验失败，请先核对后再离线收款。");
        return rows.Select(row => row.Entry.Sale).ToArray();
    }

    private async Task EnsureOfflineStockAsync(PosSaleLine[] lines, CancellationToken ct)
    {
        if (_stockCacheUnavailable) throw new FormatException("本机无法保存离线库存缓存，请联网后收银。");
        var terminal = SelectedTerminal ?? throw new FormatException("请先选择已同步的终端。");
        var outstanding = await OutstandingCashAsync(ct);
        if (!await _stockCache.CoversAsync(_saleScope, CurrentOperationsShop.Direct, terminal.Id, lines, outstanding, ct))
            throw new FormatException("离线库存缓存不足或缺失。缓存可能过期，请减少数量或联网刷新后收款。");
    }

    private async Task RememberStockCacheAsync(PosTerminal terminal, PosProduct[] products, CancellationToken ct)
    {
        try
        {
            await _stockCache.RememberAsync(_saleScope, CurrentOperationsShop.Direct, terminal.Id, products, ct);
            ct.ThrowIfCancellationRequested();
            // An empty query creates no files and does not prove that writes have recovered.
            if (products.Any(product => product.TrackInventory.HasValue))
                _stockCacheUnavailable = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _stockCacheUnavailable = true;
            System.Diagnostics.Debug.WriteLine($"POS offline stock cache unavailable: {error.GetType().Name}");
        }
    }

    private async Task DebitStockCacheAsync(PosSaleInput sale, bool direct, CancellationToken ct)
    {
        var terminal = sale.TerminalId ?? (_shift?.Id == sale.ShiftId ? SelectedTerminal?.Id : null);
        if (terminal is > 0 && sale.Scope is { } scope)
            await _stockCache.DebitAsync(scope, direct, terminal.Value, sale.Lines, ct);
    }

    private async Task RefreshStockPanelsAsync(CancellationToken ct)
    {
        _posStockStatus.IsVisible=false;
        if (FeatureVersion < 29 || SelectedTerminal is not { } terminal) return;
        _stockPanel.Children.Clear();
        try
        {
            var rows = await Get<PosLowStock[]>($"/pos/terminals/{terminal.Id}/low-stock", ct);
            ct.ThrowIfCancellationRequested();
            if (rows.Length > 0)
            {
                _posStockStatus.Text=$"有 {rows.Length} 项商品低库存，请到“设备与工具 → 库存预警”查看。";
                _posStockStatus.IsVisible=true;
                _stockPanel.Children.Add(Heading("低库存提醒"));
                foreach (var row in rows)
                    _stockPanel.Children.Add(Text($"{row.Name} · 可用 {row.Available:0.####} / 阈值 {row.ReorderPoint:0.####} · #{row.ProductId}", "PosLowStock"));
            }
        }
        catch (Exception error) when (IsTemporary(error, ct) || error is ShopOperationsRequestException)
        {
            _posStockStatus.Text="暂无法刷新低库存提醒。";_posStockStatus.IsVisible=true;
            _stockPanel.Children.Add(Text("暂无法刷新低库存提醒。"));
        }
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

}
