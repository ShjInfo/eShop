using System.Text.Json;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Pos;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopPurchasingView
{
    private InventoryPrintPanel _inventoryPrint;
    private void CloseInventoryPrint()
    {
        if (_inventoryPrint is null) return;
        _purchasingSurface.Children.Remove(_inventoryPrint); _inventoryPrint = null; _scroll.IsEnabled = true;
    }
    protected override bool OnBackButtonPressed()
    {
        if (_inventoryPrint is not null) { CloseInventoryPrint(); return true; }
        return base.OnBackButtonPressed();
    }
    private void AddInventoryPrint(string kind, long id) => _detail.Children.Add(Action("打印单据／商品标签", async ct =>
    {
        var identity = Handler.MauiContext.Services.GetRequiredService<IIdentityService>();
        var user = await identity.GetUserInfoAsync(); ct.ThrowIfCancellationRequested();
        if (user.IsGuestIdentity || string.IsNullOrWhiteSpace(user.UserId)) throw new InvalidOperationException("请先登录经营账号。");
        var shop = _shop;
        async Task<InventoryPrintDocument> Reload(CancellationToken token)
        {
            if (_shop != shop) throw new InvalidOperationException("店铺已变化，请重新打开打印。");
            await CapabilitiesAsync(token);
            return await LoadPrintDocument(kind, id, token);
        }
        var document = await Reload(ct);
        var key = InventoryPrintPanel.Preference(shop.Direct, shop.Id, user.UserId);
        var saved = Preferences.Default.Get(key, "");
        // Reuse the currently selected POS terminal only when this role can read its own session.
        if (string.IsNullOrWhiteSpace(saved) && Role is "Owner" or "Cashier")
        {
            var session = await Get<PosSaleScope>("/pos/session", ct);
            if (session.ShopId != shop.Id) throw new InvalidOperationException("打印设备的店铺归属不一致。");
            var mobile = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
            var terminal = Preferences.Default.Get(mobile ? PosTerminalPreferences.Key(shop.Direct, session) : $"pos-terminal/{shop.Direct}/{shop.Id}", "");
            if (Guid.TryParseExact(terminal, "N", out var terminalKey))
                saved = Preferences.Default.Get(mobile ? $"pos-hardware/{shop.Direct}/{shop.Id}/{session.Cashier:N}/{terminalKey:N}" : $"pos-hardware/{shop.Direct}/{shop.Id}/{terminalKey:N}", "");
        }
        PosHardwareOptions options = null;
        try { if (!string.IsNullOrWhiteSpace(saved)) { options = JsonSerializer.Deserialize<PosHardwareOptions>(saved); options?.Validate(); if (options?.Receipt == ReceiptAdapter.Fake) options = null; } }
        catch (Exception e) when (e is JsonException or ArgumentException) { options = null; }
        ct.ThrowIfCancellationRequested();
        CloseInventoryPrint();
        var panel = new InventoryPrintPanel(document, Reload, identity, user.UserId, key, options, ct) { ZIndex = 100 };
        panel.Closed += (_, _) => CloseInventoryPrint(); _inventoryPrint = panel; _scroll.IsEnabled = false;
        _purchasingSurface.Children.Add(panel);
    }));

    private async Task<InventoryPrintDocument> LoadPrintDocument(string kind, long id, CancellationToken ct)
    {
        var shop = _shop ?? throw new InvalidOperationException("没有经营店铺。");
        switch (kind)
        {
            case "purchase": return InventoryPrintDocuments.Purchase(shop.Id, shop.Name, await Get<ShopPurchaseOrder>($"/purchases/{id}", ct));
            case "receipt":
                var receipt = await Get<ShopGoodsReceipt>($"/purchase-receipts/{id}", ct);
                return InventoryPrintDocuments.Receipt(shop.Id, shop.Name, receipt, await Get<ShopPurchaseOrder>($"/purchases/{receipt.PurchaseOrderId}", ct));
            case "return":
                var returned = await Get<ShopPurchaseReturn>($"/purchase-returns/{id}", ct);
                var original = await Get<ShopGoodsReceipt>($"/purchase-receipts/{returned.GoodsReceiptId}", ct);
                return InventoryPrintDocuments.Return(shop.Id, shop.Name, returned, original, await Get<ShopPurchaseOrder>($"/purchases/{original.PurchaseOrderId}", ct));
            case "stocktake":
                var count = await Get<ShopStocktakeDocument>($"/inventory/stocktakes/{id}", ct);
                return InventoryPrintDocuments.Stocktake(shop.Id, shop.Name, count, WarehouseName(count.WarehouseId));
            case "transfer":
                var transfer = await Get<ShopStockTransferDocument>($"/inventory/transfers/{id}", ct);
                return InventoryPrintDocuments.Transfer(shop.Id, shop.Name, transfer, WarehouseName(transfer.FromWarehouseId), WarehouseName(transfer.ToWarehouseId));
            default: throw new FormatException("不支持此单据打印。");
        }
    }
}
