using Microsoft.EntityFrameworkCore;
namespace eShop.Shop.API;
public sealed class ShopMigrationService(IServiceProvider services, ILogger<ShopMigrationService> logger) : BackgroundService
{ protected override async Task ExecuteAsync(CancellationToken token) { using var scope=services.CreateScope(); var db=scope.ServiceProvider.GetRequiredService<ShopDbContext>(); try { await db.Database.MigrateAsync(token); } catch(Exception ex) { logger.LogError(ex,"Shop database migration failed"); } } }
