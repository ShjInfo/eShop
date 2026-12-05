using Dapper;
using eShop.Shop.API;
using Microsoft.Extensions.Options;
using Npgsql;

namespace eShop.PlatformAdmin.API;

// Hosted shops share the platform service host, with separate databases and object roots.
// No executable, port or database name is accepted from an HTTP caller.
public sealed class HostedShopRuntime(IConfiguration configuration, PlatformAdminRepository repository, IWebHostEnvironment environment)
{
    public async Task<string> HistoryConnectionAsync(int shopId,CancellationToken ct)
    {
        await using var platform=new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
        var shop=await platform.QuerySingleOrDefaultAsync<HistoryShop>(new CommandDefinition("""
            SELECT s.ShopInstanceKey,p.PersonGuid AS Owner,s.DatabaseName FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId
            WHERE s.Id=@shopId AND s.DatabaseName IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.ShopApplication a WHERE a.ShopId=s.Id AND a.HostingMode='self');
            """,new{shopId},cancellationToken:ct))??throw new ShopRegistrationException("店铺订单记录暂不可访问。",404);
        await VerifyAsync(configuration,shopId,shop.ShopInstanceKey,shop.Owner,shop.DatabaseName,ct);
        return new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("platformdb")){Database=shop.DatabaseName}.ConnectionString;
    }
    private sealed record HistoryShop(Guid ShopInstanceKey,Guid Owner,string DatabaseName);
    public static async Task VerifyAsync(IConfiguration configuration, int shopId, Guid key, Guid owner, string database, CancellationToken ct)
    {
        if (database != ShopProvisioningService.DatabaseName(configuration, shopId))
            throw new InvalidDataException("店铺数据库配置不匹配。");
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("platformdb")){Database=database}.ConnectionString);
        var valid = await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.ShopInstance WHERE Id=1 AND GlobalShopId=@shopId
                AND ShopInstanceKey=@key AND OwnerGlobalPersonId=@owner)
                AND (SELECT MAX(Version) FROM dbo.DatabaseVersion)=@version;
            """, new {shopId,key,owner,version=eShop.ShopHost.Runtime.DatabaseBootstrap.SupportedVersion}, cancellationToken:ct));
        if (!valid) throw new InvalidDataException("店铺服务身份或数据库版本不匹配。");
        await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.Product WHERE NOT Deleted)",cancellationToken:ct));
    }

    public async Task<ShopCatalogRepository> OpenAsync(int shopId, CancellationToken ct)
    {
        var shop=(await repository.GetManagedShopsAsync(shopId,ct)).SingleOrDefault();
        if(shop is null)throw new ShopRegistrationException("店铺不存在。",404);
        if(shop.IsDisabled)throw new ShopRegistrationException("店铺已停用。",423);
        if(shop.HostingMode=="self"||shop.ApplicationStatus is 0 or 1 or 3||shop.DatabaseProvisioningStatus!=2||string.IsNullOrWhiteSpace(shop.DatabaseName))
            throw new ShopRegistrationException("店铺服务尚未就绪。",503);
        var identity=await repository.GetShopAsync(shopId,ct) ?? throw new ShopRegistrationException("店铺不存在。",404);
        var ownership=await repository.GetShopOwnershipAsync(shopId,ct);
        if(!ownership.Active||!ownership.OwnerPersonGuid.HasValue)throw new ShopRegistrationException("店主账号当前不可用。",423);
        await VerifyAsync(configuration,shopId,identity.ShopInstanceKey,ownership.OwnerPersonGuid!.Value,shop.DatabaseName,ct);
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["ConnectionStrings:shopdb"]=new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("platformdb")){Database=shop.DatabaseName}.ConnectionString
        }).Build();
        var directory=StorageDirectory(configuration,shopId);
        Directory.CreateDirectory(directory);
        return new ShopCatalogRepository(config,environment,Options.Create(new ShopStorageOptions{Root=directory}));
    }
    internal static string StorageDirectory(IConfiguration configuration, int shopId)
    {
        var root=Path.GetFullPath(configuration["ShopProvisioning:StorageRoot"]??Path.Combine(AppContext.BaseDirectory,"hosted-shop-storage"));
        return Path.Combine(root,shopId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

public sealed class HostedShopHealthWorker(IConfiguration configuration,PlatformAdminRepository repository,ShopProvisioningService provisioning,ILogger<HostedShopHealthWorker> logger,IHostEnvironment? environment=null):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            try
            {
                await CheckAsync(ct);
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){break;}
            catch(Exception ex){logger.LogWarning(ex,"Hosted shop health check will retry");}
            try{await Task.Delay(TimeSpan.FromSeconds(30),ct);}catch(OperationCanceledException){break;}
        }
    }

    public async Task CheckAsync(CancellationToken ct)
    {
        foreach(var shop in await repository.GetManagedShopsAsync(null,ct))
        {
            if(shop.IsDisabled||shop.HostingMode=="self"||shop.ApplicationStatus is 0 or 1 or 3)continue;
            if(shop.DatabaseProvisioningStatus==1)
            {
                // InitializeAsync uses a database advisory lock: another live initializer
                // wins, while an interrupted initialization resumes without losing data.
                await provisioning.InitializeAsync(shop.Id,ct);
                continue;
            }
            if(shop.DatabaseProvisioningStatus!=2)continue;
            try
            {
                var identity=await repository.GetShopAsync(shop.Id,ct);
                var ownership=await repository.GetShopOwnershipAsync(shop.Id,ct);
                await HostedShopRuntime.VerifyAsync(configuration,shop.Id,identity!.ShopInstanceKey,ownership.OwnerPersonGuid!.Value,shop.DatabaseName!,ct);
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex)
            {
                await using var connection=new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
                await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.Shop SET DatabaseProvisioningStatus=3 WHERE Id=@Id AND DatabaseProvisioningStatus=2",new{shop.Id},cancellationToken:ct));
                logger.LogError(ex,"Hosted shop {ShopId} health check failed; initialization retry required",shop.Id);
                continue;
            }
            try
            {
                await using var db = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("platformdb"))
                    { Database = shop.DatabaseName }.ConnectionString);
                await db.OpenAsync(ct);
                var now=DateTimeOffset.UtcNow;
                await HostedShopCommerce.PurgeExpiredTranscriptSourcesAsync(db,now,ct);
                await HostedShopCommerce.MarkOverdueMaintenanceFaultsAsync(db,now,ct);
                await ShopOnlineStock.ExpireOrdersAsync(db, 32, ct);
                if(environment is not null && HostedCheckoutPayment.ReadBaseUrl(configuration,environment) is { } gateway)
                {
                    if (await db.ExecuteScalarAsync<bool>(new CommandDefinition(
                            "SELECT EXISTS(SELECT 1 FROM dbo.StorePickup WHERE ExpiresAt IS NOT NULL AND CompletedAt IS NULL)", cancellationToken:ct)))
                        await HostedShopCommerce.ProcessPickupRefundsAsync(db,gateway,ct);
                    if (await db.ExecuteScalarAsync<bool>(new CommandDefinition(
                            "SELECT to_regclass('dbo.downloadorder') IS NOT NULL", cancellationToken:ct))
                        && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                            SELECT EXISTS (SELECT 1 FROM dbo.DownloadOrder d JOIN dbo.ShopOrder o ON o.Id=d.OrderId
                            WHERE d.RefundKey IS NOT NULL AND d.NextRefundAttempt<=clock_timestamp() AND o.OrderStatus=2 AND o.RefundedAmount=0)
                            """, cancellationToken:ct)))
                        await HostedShopCommerce.ProcessDownloadRefundsAsync(db, gateway, ct);
                    if (await db.ExecuteScalarAsync<bool>(new CommandDefinition(
                            "SELECT to_regclass('dbo.undeliveredrefund') IS NOT NULL", cancellationToken:ct))
                        && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                            SELECT EXISTS (SELECT 1 FROM dbo.UndeliveredRefund WHERE AppliedOnUtc IS NULL AND NextAttempt<=clock_timestamp())
                            """, cancellationToken:ct)))
                        await HostedShopCommerce.ProcessUndeliveredRefundsAsync(db, gateway, ct);
                    if (await db.ExecuteScalarAsync<bool>(new CommandDefinition(
                            "SELECT to_regclass('dbo.hostedreturnrefund') IS NOT NULL", cancellationToken:ct))
                        && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                            SELECT EXISTS (SELECT 1 FROM dbo.HostedReturnRefund WHERE AppliedOnUtc IS NULL AND NextAttempt<=clock_timestamp())
                            """, cancellationToken:ct)))
                        await HostedShopCommerce.ProcessReturnRefundsAsync(db, gateway, ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS (SELECT 1 FROM dbo.CourierServiceOrder
                            WHERE State IN ('Returned','CanceledBeforePickup') AND RefundKey IS NOT NULL AND NextRefundAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessCourierRefundsAsync(db,gateway,ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.CleaningRefund WHERE AppliedAt IS NULL AND NextAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessCleaningRefundsAsync(db,gateway,ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.MovingRefund WHERE AppliedAt IS NULL AND NextAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessMovingRefundsAsync(db,gateway,ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.RepairRefund WHERE AppliedAt IS NULL AND NextAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessRepairRefundsAsync(db,gateway,ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.CrewRefund WHERE AppliedAt IS NULL AND NextAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessCrewRefundsAsync(db,gateway,ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.DocumentServiceRefund WHERE AppliedAt IS NULL AND NextAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessDocumentRefundsAsync(db,gateway,ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.ReferralRefund WHERE AppliedAt IS NULL AND NextAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessReferralRefundsAsync(db,gateway,ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.EventRegistrationRefund WHERE AppliedAt IS NULL AND NextAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessEventRefundsAsync(db,gateway,ct);
                    if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS(SELECT 1 FROM dbo.OccasionRefund WHERE AppliedAt IS NULL AND NextAttempt<=clock_timestamp())
                        """,cancellationToken:ct)))
                        await HostedShopCommerce.ProcessOccasionRefundsAsync(db,gateway,ct);
                }
            }
            catch (ShopOperationException error) when (error.StatusCode == 423) { }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Hosted shop {ShopId} stock expiration will retry", shop.Id);
            }
        }
    }
}
