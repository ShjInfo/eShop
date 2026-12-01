using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.Shop.Backups;

public static class SingleShopRecovery
{
    public static void AddSingleShopRecovery(this WebApplicationBuilder builder)
    {
        var options=builder.Configuration.GetSection("ShopBackups").Get<ShopBackupOptions>()??new();
        builder.Services.AddSingleton(options);builder.Services.AddSingleton<BackupStore>();builder.Services.AddSingleton<BackupTools>();
        builder.Services.AddSingleton<ShopBackupEngine>();builder.Services.AddSingleton<IBackupTargetProvider,SingleShopBackupTargets>();
        builder.Services.AddSingleton<BackupCoordinator>();builder.Services.AddHostedService(sp=>sp.GetRequiredService<BackupCoordinator>());
    }
    public static void MapSingleShopRecovery(this WebApplication app)
    {
        app.MapShopRecovery("/api/shop/recovery",async(c,ct)=>
            (await c.RequestServices.GetRequiredService<IBackupTargetProvider>().ListAsync(ct)).SingleOrDefault()??throw new InvalidOperationException("本店备份身份尚未登记，请联系平台。"),
            (c,ct)=>Task.FromResult(c.User.IsInRole("PlatformAdministrators")&&c.User.IsInRole("Registered")&&!c.User.IsInRole("Guests")&&c.User.HasClaim("scope","platform-admin")));
        app.Use(async(c,next)=>
        {
            if(!HttpMethods.IsGet(c.Request.Method)&&(c.Request.Path.StartsWithSegments("/api/shop")||c.Request.Path.StartsWithSegments("/api/catalog"))&&!c.Request.Path.StartsWithSegments("/api/shop/recovery")
                &&c.RequestServices.GetRequiredService<BackupStore>().HasRecoveryGate())
            {
                var targets=await c.RequestServices.GetRequiredService<IBackupTargetProvider>().ListAsync(c.RequestAborted);
                if(targets.Any(t=>c.RequestServices.GetRequiredService<ShopBackupEngine>().RecoveryReadOnly(t)))
                {c.Response.StatusCode=423;await c.Response.WriteAsJsonAsync(new{detail="本店处于恢复核对中，营业写入暂未开放。"});return;}
            }
            await next();
        });
    }
}
