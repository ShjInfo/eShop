using eShop.Ordering.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace eShop.Ordering.API.Services;

public sealed class UnpaidOrderCleanupService(IServiceScopeFactory scopeFactory, ILogger<UnpaidOrderCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OrderingContext>();
                var cutoff = DateTime.UtcNow.AddDays(-15);
                var orders = await db.Orders.Where(x => x.OrderDate < cutoff && x.OrderStatus != eShop.Ordering.Domain.AggregatesModel.OrderAggregate.OrderStatus.Paid && x.OrderStatus != eShop.Ordering.Domain.AggregatesModel.OrderAggregate.OrderStatus.Shipped).ToListAsync(stoppingToken);
                if (orders.Count == 0) continue;
                db.Orders.RemoveRange(orders);
                await db.SaveChangesAsync(stoppingToken);
                logger.LogInformation("Removed {Count} unpaid orders older than 15 days", orders.Count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex) { logger.LogError(ex, "Unpaid order cleanup failed"); }
        }
    }
}
