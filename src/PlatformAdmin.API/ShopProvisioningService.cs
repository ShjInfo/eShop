using System.Collections.Concurrent;
using Dapper;
using eShop.SelfHosting;
using eShop.ShopHost.Runtime;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed class ShopProvisioningService(IConfiguration configuration, PlatformAdminRepository repository, ILogger<ShopProvisioningService> logger)
{
    private readonly ConcurrentDictionary<int, Task> _running = new();
    public async Task<ShopProvisioningStart> StartAsync(int shopId, CancellationToken ct)
    {
        var shop=(await repository.GetManagedShopsAsync(shopId,ct)).SingleOrDefault() ?? throw new ShopRegistrationException("店铺不存在。",404);
        if(shop.IsDisabled)throw new ShopRegistrationException("该店铺已停用，请先启用后再初始化。",409);
        if((shop.State&1)==0)throw new ShopRegistrationException("店铺尚未完成注册。",409);
        if(shop.ApplicationStatus is 0 or 1 or 3)throw new ShopRegistrationException("请先完成申请审核和店主授权。",409);
        if(await repository.IsSelfHostedApplicationAsync(shopId,ct))throw new ShopRegistrationException("自有主机店铺请使用本机安装包初始化。",409);
        if(shop.DatabaseProvisioningStatus==2)
        {
            try
            {
                var identity=await repository.GetShopAsync(shopId,ct);
                var ownership=await repository.GetShopOwnershipAsync(shopId,ct);
                await HostedShopRuntime.VerifyAsync(configuration,shopId,identity!.ShopInstanceKey,ownership.OwnerPersonGuid!.Value,shop.DatabaseName!,ct);
                return new(shopId,2,false,"店铺服务与 PostgreSQL 数据库检查通过。");
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex)
            {
                logger.LogWarning(ex,"Hosted shop {ShopId} needs initialization recovery",shopId);
                await repository.MarkProvisioningFailedAsync(shopId,ct);
            }
        }
        if(!Uri.TryCreate(configuration["ShopProvisioning:PlatformBaseUrl"],UriKind.Absolute,out var platformUri)
            || platformUri.Scheme is not ("http" or "https"))throw new ShopRegistrationException("请配置有效的平台服务地址。",503);
        if(!_running.TryAdd(shopId,Task.CompletedTask))return new(shopId,1,false,"店铺正在初始化。");
        var task=Task.Run(()=>InitializeAsync(shopId,CancellationToken.None));
        _running[shopId]=task;
        _=task.ContinueWith(_=>_running.TryRemove(shopId,out var ignored),TaskScheduler.Default);
        return new(shopId,1,true,"已启动店铺 PostgreSQL 数据库初始化。");
    }

    public async Task InitializeAsync(int shopId,CancellationToken ct)
    {
        await using var platform=new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
        await platform.OpenAsync(ct);
        var locked=await platform.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT pg_try_advisory_lock(751029, @shopId)",new{shopId},cancellationToken:ct));
        if(!locked)return;
        try
        {
            var shop=await platform.QuerySingleOrDefaultAsync<HostedShop>(new CommandDefinition("""
                SELECT s.Id,s.ShopInstanceKey,s.Name,p.PersonGuid AS OwnerGlobalPersonId,p.Username AS OwnerUsername,
                    (SELECT Id FROM dbo.Store ORDER BY Id LIMIT 1) AS PlatformStoreId
                FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId WHERE s.Id=@shopId AND NOT s.IsDisabled AND p.Active AND NOT p.Deleted
                    AND EXISTS(SELECT 1 FROM dbo.PersonRoles pr JOIN dbo.CustomerRole r ON r.Id=pr.CustomerRole_Id
                        WHERE pr.Person_Id=p.Id AND r.Active AND r.SystemName='ShopAdministrators');
                """,new{shopId},cancellationToken:ct)) ?? throw new InvalidOperationException("店铺不存在或已停用。");
            var database=DatabaseName(configuration,shopId);
            await platform.ExecuteAsync(new CommandDefinition("UPDATE dbo.Shop SET DatabaseProvisioningStatus=1,DatabaseName=@database WHERE Id=@shopId",new{database,shopId},cancellationToken:ct));
            var target=new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("platformdb")){Database=database};
            await using(var master=new NpgsqlConnection(new NpgsqlConnectionStringBuilder(target.ConnectionString){Database="postgres"}.ConnectionString))
            {
                await master.OpenAsync(ct);
                if(!await master.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM pg_database WHERE datname=@database)",new{database},cancellationToken:ct)))
                    await master.ExecuteAsync(new CommandDefinition($"CREATE DATABASE \"{database}\"",cancellationToken:ct));
            }
            var platformUrl=configuration["ShopProvisioning:PlatformBaseUrl"] ?? throw new InvalidOperationException("缺少平台地址。");
            var manifest=new InstallManifest(shop.Id,shop.ShopInstanceKey,shop.Name,shop.OwnerGlobalPersonId,shop.OwnerUsername,shop.PlatformStoreId,
                platformUrl,configuration["Identity:Url"]??"",Guid.NewGuid(),"");
            await DatabaseBootstrap.InitializeAsync(new LocalSettings(manifest,target.ConnectionString),ct);
            await using(var runtime=new NpgsqlConnection(target.ConnectionString))
            {
                await runtime.OpenAsync(ct);
                await using var transaction=await runtime.BeginTransactionAsync(ct);
                var templates=await platform.QueryAsync<SeedTemplate>(new CommandDefinition("""
                    SELECT TemplateKey,TemplateVersion,Name,ShortDescription,FullDescription,Price,StockQuantity,Sku,Published
                    FROM dbo.Product WHERE ShopId IS NULL AND IsPlatformTemplate AND NOT Deleted AND TemplateKey IS NOT NULL;
                    """,cancellationToken:ct));
                foreach(var template in templates)
                    await runtime.ExecuteAsync(new CommandDefinition("""
                        INSERT INTO dbo.Product(SourceTemplateKey,SourceTemplateVersion,Name,ShortDescription,FullDescription,Price,StockQuantity,Sku,Published)
                        SELECT @TemplateKey,@TemplateVersion,@Name,@ShortDescription,@FullDescription,@Price,@StockQuantity,@Sku,@Published
                        WHERE NOT EXISTS(SELECT 1 FROM dbo.Product WHERE SourceTemplateKey=@TemplateKey);
                        """,template,transaction,cancellationToken:ct));
                await transaction.CommitAsync(ct);
            }
            await HostedShopRuntime.VerifyAsync(configuration,shopId,shop.ShopInstanceKey,shop.OwnerGlobalPersonId,database,ct);
            var storage=Path.GetFullPath(configuration["ShopProvisioning:StorageRoot"]??Path.Combine(AppContext.BaseDirectory,"hosted-shop-storage"));
            Directory.CreateDirectory(Path.Combine(storage,shopId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            await platform.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.Shop SET DatabaseProvisioningStatus=2,DatabaseProvisionedOnUtc=COALESCE(DatabaseProvisionedOnUtc,now())
                WHERE Id=@shopId
                """,new{shopId},cancellationToken:ct));
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception ex)
        {
            await repository.MarkProvisioningFailedAsync(shopId,CancellationToken.None);
            logger.LogError(ex,"PostgreSQL shop {ShopId} initialization failed",shopId);
        }
        finally {await platform.ExecuteAsync("SELECT pg_advisory_unlock(751029,@shopId)",new{shopId});}
    }
    public static string DatabaseName(IConfiguration configuration,int shopId)
    {
        var prefix=configuration["ShopProvisioning:DatabasePrefix"]??"eshop_shop";
        if(!System.Text.RegularExpressions.Regex.IsMatch(prefix,"^[a-z][a-z0-9_]{0,40}$")||shopId<=0)throw new InvalidOperationException("店铺数据库命名配置无效。");
        return $"{prefix}_{shopId:D10}";
    }
    private sealed record HostedShop(int Id,Guid ShopInstanceKey,string Name,Guid OwnerGlobalPersonId,string OwnerUsername,int PlatformStoreId);
    private sealed record SeedTemplate(Guid TemplateKey,int TemplateVersion,string Name,string? ShortDescription,string? FullDescription,decimal Price,int StockQuantity,string? Sku,bool Published);
}
public sealed record ShopProvisioningStart(int ShopId, byte Status, bool Started, string Message);
