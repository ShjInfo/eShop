using eShop.ClientApp.Services.Pos;

namespace eShop.ClientApp.Services.PersonalLedger;

public static class PlatformLedgerReader
{
    public static async Task<LedgerImportResult> ReadAsync(IPosMemberCheckoutService service, CancellationToken ct)
    {
        var entries = new List<LedgerEntry>();
        var errors = new List<string>();
        int skipped = 0;
        foreach (var shop in await service.ShopsAsync(ct))
        {
            try
            {
                for (int pageIndex = 0; pageIndex < 500; pageIndex++)
                {
                    var page = await service.ConsumptionHistoryAsync(shop.Id, pageIndex, ct);
                    foreach (var order in page.Orders)
                    {
                        if (order.IsSimulated || order.Amount <= 0) { skipped++; continue; }
                        // Import only settled consumption, never customer payment declarations or unpaid orders.
                        if (order.HasReturns || order.Status is not ("Paid" or "Applied"))
                        { errors.Add($"{shop.Name} {order.Number}：有退货或状态为 {order.Status}，未导入。请核对付款和退款；已记入的原流水请手动更正。"); continue; }
                        entries.Add(new LedgerEntry
                        {
                            Id = LedgerEntry.Key("平台消费", $"{shop.Id}:{order.Id}"),
                            OccurredAt = order.CreatedOnUtc.ToLocalTime(), Amount = order.Amount,
                            Currency = order.CurrencyCode.ToUpperInvariant(), Source = "平台消费", Category = "购物",
                            Counterparty = shop.Name, Reference = $"{shop.Id}:{order.Id}",
                            Note = $"订单 {order.Number} · {string.Join("、", order.Items.Select(x => x.Name))}"
                        });
                    }
                    if ((long)(pageIndex + 1) * page.PageSize >= page.Total || page.Orders.Length == 0) break;
                    if (pageIndex == 499) errors.Add($"{shop.Name}：记录较多，仅读取前 10000 条。");
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            { errors.Add($"{shop.Name}：消费记录暂不可读取，请稍后重试。"); }
        }
        return new(entries, skipped, errors);
    }
}
