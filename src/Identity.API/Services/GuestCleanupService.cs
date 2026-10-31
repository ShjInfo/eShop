using eShop.Identity.API.Data;
using Microsoft.EntityFrameworkCore;

namespace eShop.Identity.API.Services;

public sealed class GuestCleanupService(IServiceScopeFactory scopeFactory, ILogger<GuestCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var cutoff = DateTime.UtcNow;
                var guests = await db.Users.Where(x => x.GuestExpiresAt != null && x.GuestExpiresAt < cutoff).ToListAsync(stoppingToken);
                if (guests.Count == 0) continue;
                db.Users.RemoveRange(guests);
                await db.SaveChangesAsync(stoppingToken);
                logger.LogInformation("Removed {Count} expired guest identities", guests.Count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex) { logger.LogError(ex, "Guest cleanup failed"); }
        }
    }
}
