using System.Text.Json;
using eShop.Shop.API;
using eShop.WebApp.Services.Commerce;

namespace eShop.WebApp.Services.Operations;

public static class WebInventoryPrinting
{
    public static bool Supports(string module) => module is "purchases" or "receipts" or "purchase-returns" or "stocktakes" or "transfers";
    public static async Task<InventoryPrintDocument> Read(WebOperationPage page, WebStoreClient client)
    {
        if (!Supports(page.Module.Key) || page.Id is null || page.Data is null) throw new FormatException("请先选择本店单据。");
        T Doc<T>() => page.Data.Deserialize<T>(WebOperationFields.Json) ?? throw new FormatException("单据内容不完整。");
        async Task<T> Get<T>(string path) where T : class => (await client.OperationAsync(page.Scope.Store.ShopId, "api/shop/" + path))?.Deserialize<T>(WebOperationFields.Json) ?? throw new FormatException("无法读取原始单据。");
        var shop = page.Scope.Store.ShopId; var name = page.Scope.Store.ShopName;
        switch (page.Module.Key)
        {
            case "purchases": return InventoryPrintDocuments.Purchase(shop, name, Doc<ShopPurchaseOrder>());
            case "receipts":
                var receipt = Doc<ShopGoodsReceipt>();
                return InventoryPrintDocuments.Receipt(shop, name, receipt, await Get<ShopPurchaseOrder>($"purchases/{receipt.PurchaseOrderId}"));
            case "purchase-returns":
                var returned = Doc<ShopPurchaseReturn>(); var original = await Get<ShopGoodsReceipt>($"purchase-receipts/{returned.GoodsReceiptId}");
                return InventoryPrintDocuments.Return(shop, name, returned, original, await Get<ShopPurchaseOrder>($"purchases/{original.PurchaseOrderId}"));
            default:
                var warehouses = await Get<ShopWarehouseDto[]>("inventory/warehouses");
                string Warehouse(long id) => warehouses.FirstOrDefault(x => x.Id == id)?.Name ?? $"仓库 #{id}";
                if (page.Module.Key == "stocktakes") { var count = Doc<ShopStocktakeDocument>(); return InventoryPrintDocuments.Stocktake(shop, name, count, Warehouse(count.WarehouseId)); }
                var transfer = Doc<ShopStockTransferDocument>();
                return InventoryPrintDocuments.Transfer(shop, name, transfer, Warehouse(transfer.FromWarehouseId), Warehouse(transfer.ToWarehouseId));
        }
    }
}
