using Dapper;
using eShop.Shop.Backups;
using Microsoft.AspNetCore.Authorization;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed class HostedShopBackupTargets(IConfiguration configuration):IBackupTargetProvider
{
    public async Task<IReadOnlyList<BackupTarget>> ListAsync(CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(configuration.GetConnectionString("platformdb"));await db.OpenAsync(ct);
        var rows=await db.QueryAsync<Row>(new CommandDefinition("""
            SELECT s.Id,s.ShopInstanceKey,p.PersonGuid AS Owner,s.Name,s.DatabaseName FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId
            WHERE s.DatabaseName IS NOT NULL AND s.DatabaseProvisioningStatus=2
              AND NOT EXISTS(SELECT 1 FROM dbo.ShopApplication a WHERE a.ShopId=s.Id AND a.HostingMode='self')
            """,cancellationToken:ct));
        return rows.Select(r=>
        {
            if(r.DatabaseName!=ShopProvisioningService.DatabaseName(configuration,r.Id))throw new InvalidDataException("店铺备份数据库配置不匹配。");
            return new BackupTarget(r.Id,r.ShopInstanceKey,r.Owner,r.Name,
                new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("platformdb")){Database=r.DatabaseName}.ConnectionString,
                HostedShopRuntime.StorageDirectory(configuration,r.Id));
        }).ToArray();
    }
    private sealed record Row(int Id,Guid ShopInstanceKey,Guid Owner,string Name,string DatabaseName);
}

public static class HostedShopRecovery
{
    public static void AddHostedShopRecovery(this WebApplicationBuilder builder)
    {
        var options=builder.Configuration.GetSection("ShopBackups").Get<ShopBackupOptions>()??new();
        builder.Services.AddSingleton(options);builder.Services.AddSingleton<BackupStore>();builder.Services.AddSingleton<BackupTools>();
        builder.Services.AddSingleton<ShopBackupEngine>();builder.Services.AddSingleton<IBackupTargetProvider,HostedShopBackupTargets>();
        builder.Services.AddSingleton<BackupCoordinator>();builder.Services.AddHostedService(sp=>sp.GetRequiredService<BackupCoordinator>());
    }
    public static void MapHostedShopRecovery(this WebApplication app)
    {
        // Recovery management must still be reachable when the shop database itself cannot open.
        app.Use(async(c,next)=>
        {
            var parts=c.Request.Path.Value?.Split('/',StringSplitOptions.RemoveEmptyEntries)??[];
            if(parts.Length<3||parts[0]!="api"||parts[1]!="shop-recovery"||!int.TryParse(parts[2],out var id)){await next();return;}
            var repository=c.RequestServices.GetRequiredService<PlatformAdminRepository>();
            var managed=(await repository.GetManagedShopsAsync(id,c.RequestAborted)).SingleOrDefault();
            if(managed?.HostingMode!="self"){await next();return;}
            var ownership=await repository.GetShopOwnershipAsync(id,c.RequestAborted);
            var admin=await AdministratorAsync(c,c.RequestAborted);
            var registered=c.User.Identity?.IsAuthenticated==true&&c.User.IsInRole("Registered")&&!c.User.IsInRole("Guests")&&c.User.HasClaim("scope","shops");
            if(!admin&&(!registered||!ownership.Active||ownership.OwnerPersonGuid?.ToString()!=c.User.FindFirst("global_person_id")?.Value))
            {c.Response.StatusCode=403;return;}
            var operation=string.Join('/',parts.Skip(3));
            if(c.Request.ContentLength>1024*1024){c.Response.StatusCode=413;return;}
            using var bytes=new MemoryStream();var buffer=new byte[8192];int read;
            while((read=await c.Request.Body.ReadAsync(buffer,c.RequestAborted))>0)
            {
                if(bytes.Length+read>1024*1024){c.Response.StatusCode=413;return;}
                await bytes.WriteAsync(buffer.AsMemory(0,read),c.RequestAborted);
            }
            var reply=await c.RequestServices.GetRequiredService<SelfHostedProxy>().ForwardAsync(id,
                new(Guid.NewGuid(),c.Request.Method,"/api/shop/recovery"+(operation.Length>0?"/"+operation:""),c.Request.Headers.Authorization.ToString(),c.Request.ContentType,bytes.ToArray()),c.RequestAborted);
            c.Response.StatusCode=reply.Status;c.Response.ContentType=reply.ContentType??"application/json";
            c.Response.Headers.CacheControl="no-store";await c.Response.Body.WriteAsync(reply.Body,c.RequestAborted);
        });
        app.MapShopRecovery("/api/shop-recovery/{shopId:int}",async(c,ct)=>
        {
            var id=int.Parse(c.Request.RouteValues["shopId"]!.ToString()!);
            var ownership=await c.RequestServices.GetRequiredService<PlatformAdminRepository>().GetShopOwnershipAsync(id,ct);
            var admin=await AdministratorAsync(c,ct);
            if(!admin&&(!ownership.Active||ownership.OwnerPersonGuid?.ToString()!=c.User.FindFirst("global_person_id")?.Value))throw new UnauthorizedAccessException();
            return await c.RequestServices.GetRequiredService<IBackupTargetProvider>().FindAsync(id,ct)??throw new ArgumentException("店铺尚无可备份的托管数据库。自托管店铺请连接店铺主机。");
        },AdministratorAsync);
    }
    private static async Task<bool> AdministratorAsync(HttpContext c,CancellationToken ct)=>
        (await c.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(c.User,null,"PlatformAdmin")).Succeeded
        &&Guid.TryParse(c.User.FindFirst("global_person_id")?.Value,out var actor)
        &&await c.RequestServices.GetRequiredService<PlatformAdminRepository>().IsPlatformAdminAsync(actor,ct);
}
