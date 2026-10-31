using eShop.Ordering.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace eShop.Ordering.API.Apis;

public static class RecurringPaymentsApi
{
    public static void MapRecurringPaymentsApi(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/recurring-payments", async (CreateRecurringPaymentRequest request, OrderingContext db, CancellationToken ct) =>
        {
            if (request.CycleLength <= 0 || request.TotalCycles <= 0) return Results.BadRequest("周期和总期数必须大于零");
            if (!Guid.TryParse(request.CustomerId, out var customerId)) return Results.BadRequest("CustomerId 无效");
            var now = DateTime.UtcNow;
            var plan = new RecurringPaymentPlan { RecurringPaymentKey = Guid.NewGuid(), CustomerId = customerId, InitialOrderGroupKey = request.InitialOrderGroupKey, InitialShopOrderKey = request.InitialShopOrderKey, CycleLength = request.CycleLength, CyclePeriod = request.CyclePeriod, TotalCycles = request.TotalCycles, CompletedCycles = 0, StartDateUtc = request.StartDateUtc ?? now, NextRunAtUtc = request.StartDateUtc ?? now, IsActive = true, IsDeleted = false, CreatedOnUtc = now, UpdatedOnUtc = now };
            db.RecurringPaymentPlans.Add(plan);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/recurring-payments/{plan.RecurringPaymentKey}", plan);
        }).RequireAuthorization();

        app.MapGet("/api/recurring-payments", async (string customerId, OrderingContext db, CancellationToken ct) =>
        {
            if (!Guid.TryParse(customerId, out var id)) return Results.BadRequest("CustomerId 无效");
            return Results.Ok(await db.RecurringPaymentPlans.AsNoTracking().Where(x => x.CustomerId == id && !x.IsDeleted).OrderByDescending(x => x.CreatedOnUtc).ToListAsync(ct));
        }).RequireAuthorization();

        app.MapPost("/api/recurring-payments/{key:guid}/cancel", async (Guid key, OrderingContext db, CancellationToken ct) =>
        {
            var plan = await db.RecurringPaymentPlans.SingleOrDefaultAsync(x => x.RecurringPaymentKey == key && !x.IsDeleted, ct);
            if (plan is null) return Results.NotFound();
            plan.IsActive = false; plan.UpdatedOnUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { plan.RecurringPaymentKey, plan.IsActive });
        }).RequireAuthorization();
    }
}

public sealed record CreateRecurringPaymentRequest(string CustomerId, Guid InitialOrderGroupKey, Guid InitialShopOrderKey, int CycleLength, int CyclePeriod, int TotalCycles, DateTime? StartDateUtc);
