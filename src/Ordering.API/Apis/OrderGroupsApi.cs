using eShop.Ordering.API.Services;
using eShop.Ordering.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace eShop.Ordering.API.Apis;

public static class OrderGroupsApi
{
    public static void MapOrderGroupsApi(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/orders/refunds/confirmations", ShopRefundRelay.AcceptAsync).AllowAnonymous();
        app.MapPost("/api/orders/order-groups/calculate", (CalculateOrderGroupRequest request) =>
        {
            if (request.Items is null || request.Items.Count == 0) return Results.BadRequest("订单不能为空");
            if (request.Items.Any(x => x.ShopId <= 0 || x.Quantity <= 0 || x.UnitPrice < 0)) return Results.BadRequest("订单项金额或数量无效");
            var subtotal = request.Items.Sum(x => (x.TierUnitPrice ?? x.UnitPrice) * x.Quantity);
            var discount = Math.Clamp(request.DiscountAmount + request.ShopDiscountAmount, 0m, subtotal);
            var giftCard = Math.Clamp(request.GiftCardAmount, 0m, subtotal - discount);
            var points = Math.Clamp(request.RewardPointsAmount, 0m, subtotal - discount - giftCard);
            var freight = Math.Max(0m, request.FreightAmount);
            var shops = request.Items.GroupBy(x => x.ShopId).Select(g => new { ShopId = g.Key, Subtotal = g.Sum(x => x.UnitPrice * x.Quantity), ItemCount = g.Sum(x => x.Quantity) }).ToArray();
            var shopSubtotal = shops.Sum(x => x.Subtotal);
            var detail = shops.Select(x => new { x.ShopId, x.Subtotal, DiscountAmount = shopSubtotal == 0 ? 0 : Math.Round(discount * x.Subtotal / shopSubtotal, 2), FreightAmount = shops.Length == 0 ? 0 : Math.Round(freight / shops.Length, 2) }).Select(x => new { x.ShopId, x.Subtotal, x.DiscountAmount, x.FreightAmount, PayableAmount = x.Subtotal - x.DiscountAmount + x.FreightAmount }).ToArray();
            return Results.Ok(new { CurrencyCode = request.CurrencyCode ?? "CNY", Subtotal = subtotal, TierPriceDiscountAmount = request.Items.Sum(x => Math.Max(0, x.UnitPrice - (x.TierUnitPrice ?? x.UnitPrice)) * x.Quantity), ShopDiscountAmount = request.ShopDiscountAmount, PlatformDiscountAmount = request.DiscountAmount, GiftCardAmount = giftCard, RewardPointsAmount = points, FreightAmount = freight, PayableAmount = subtotal - discount - giftCard - points + freight, Shops = detail });
        }).RequireAuthorization();
        app.MapGet("/api/orders/order-groups/{orderGroupId:long}/payments", async (long orderGroupId, OrderingContext db, CancellationToken ct) => Results.Ok(await db.PlatformPayments.AsNoTracking().Where(x => x.OrderGroupId == orderGroupId).Select(x => new { x.Id, x.Amount, x.PaymentMethod, x.PaymentStatus, Allocations = db.PaymentAllocations.Where(a => a.PlatformPaymentId == x.Id).ToList() }).ToListAsync(ct))).RequireAuthorization();
        app.MapPost("/api/orders/order-groups/{orderGroupId:long}/refunds", async (long orderGroupId, RefundRequest request, OrderingContext db, CancellationToken ct) => { var group=await db.OrderGroups.FindAsync([orderGroupId],ct); if(group is null)return Results.NotFound(); if(request.Amount<=0 || request.Amount>group.PayableAmount)return Results.BadRequest("退款金额无效"); request.Id=0; request.RefundKey=Guid.NewGuid(); request.OrderGroupId=orderGroupId; request.Status=0; request.CreatedOnUtc=DateTime.UtcNow; db.RefundRequests.Add(request); await db.SaveChangesAsync(ct); return Results.Created($"/api/orders/refunds/{request.RefundKey}",request); }).RequireAuthorization();
        app.MapGet("/api/orders/order-groups/{orderGroupId:long}/refunds", async (long orderGroupId, OrderingContext db, CancellationToken ct) => Results.Ok(await db.RefundRequests.AsNoTracking().Where(x=>x.OrderGroupId==orderGroupId).OrderByDescending(x=>x.CreatedOnUtc).ToListAsync(ct))).RequireAuthorization();
        app.MapPost("/api/orders/refunds/{key:guid}/process", async (Guid key, OrderingContext db, CancellationToken ct) =>
        {
            var query = db.RefundRequests.Where(refund => refund.RefundKey == key);
            var processedOn = DateTime.UtcNow;
            var changed = await query.Where(refund => refund.Status == 0)
                .ExecuteUpdateAsync(setters => setters.SetProperty(refund => refund.Status, 1)
                    .SetProperty(refund => refund.ProcessedOnUtc, processedOn), ct);
            var refund = await query.AsNoTracking().SingleOrDefaultAsync(ct);
            if (refund is null)
                return Results.NotFound();
            return changed == 0 ? Results.BadRequest("退款已处理") : Results.Ok(refund);
        }).RequireAuthorization();
        app.MapPost("/api/orders/order-groups", async (CreateOrderGroupRequest request, OrderingContext db, CancellationToken ct) =>
        {
            if (request.Items is null || request.Items.Count == 0) return Results.BadRequest("订单不能为空");
            if (request.Items.Any(x => x.ShopId <= 0)) return Results.BadRequest("每个订单项必须包含 ShopId");
            var group = new OrderGroup { OrderGroupGuid = Guid.NewGuid(), PersonId = request.CustomerId, CurrencyCode = request.CurrencyCode ?? "CNY", CreatedOnUtc = DateTime.UtcNow, PaymentStatus = 0, OrderStatus = 1 };
            var subtotal = request.Items.Sum(x => (x.TierUnitPrice ?? x.UnitPrice) * x.Quantity); var discount = Math.Clamp(request.DiscountAmount + request.ShopDiscountAmount, 0m, subtotal); var giftCard = Math.Clamp(request.GiftCardAmount, 0m, subtotal - discount); var points = Math.Clamp(request.RewardPointsAmount, 0m, subtotal - discount - giftCard); var freight = Math.Max(0m, request.FreightAmount); group.Subtotal = subtotal; group.DiscountAmount = discount + giftCard + points; group.FreightAmount = freight; group.PayableAmount = subtotal - discount - giftCard - points + freight;
            db.OrderGroups.Add(group);
            var payment = new PlatformPayment { OrderGroupId = group.Id, PaymentMethod = request.PaymentMethod ?? "Online", Amount = group.PayableAmount, CurrencyCode = group.CurrencyCode, PaymentStatus = 0, IdempotencyKey = request.IdempotencyKey ?? Guid.NewGuid().ToString("N"), CreatedOnUtc = DateTime.UtcNow, ReconciliationStatus = 0 };
            await db.SaveChangesAsync(ct);
            payment.OrderGroupId = group.Id; db.PlatformPayments.Add(payment);
            var shopSubtotal = request.Items.Sum(x => x.UnitPrice * x.Quantity);
            foreach (var shop in request.Items.GroupBy(x => x.ShopId))
            {
                var key = Guid.NewGuid();
                var amount = shop.Sum(x => x.UnitPrice * x.Quantity); var shopDiscount = shopSubtotal == 0 ? 0 : Math.Round(discount * amount / shopSubtotal, 2); var shopFreight = Math.Round(freight / request.Items.Select(x => x.ShopId).Distinct().Count(), 2);
                db.PaymentAllocations.Add(new PaymentAllocation { PlatformPaymentId = payment.Id, PlatformShopOrderKey = key, Amount = amount - shopDiscount + shopFreight, CreatedOnUtc = DateTime.UtcNow });
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { orderGroupId = group.Id, orderGroupKey = group.OrderGroupGuid, paymentId = payment.Id, shopOrderCount = request.Items.Select(x => x.ShopId).Distinct().Count() });
        }).RequireAuthorization();
    }
}

public sealed record CreateOrderGroupRequest(string CustomerId, string CurrencyCode, string PaymentMethod, string IdempotencyKey, List<OrderGroupItemRequest> Items, decimal DiscountAmount = 0, decimal FreightAmount = 0, decimal ShopDiscountAmount = 0, decimal GiftCardAmount = 0, decimal RewardPointsAmount = 0);
public sealed record CalculateOrderGroupRequest(string CurrencyCode, List<OrderGroupItemRequest> Items, decimal DiscountAmount = 0, decimal FreightAmount = 0, decimal ShopDiscountAmount = 0, decimal GiftCardAmount = 0, decimal RewardPointsAmount = 0);
public sealed record OrderGroupItemRequest(int ProductId, int ShopId, Guid ShopKey, Guid ProductKey, decimal UnitPrice, int Quantity, decimal? TierUnitPrice = null);
