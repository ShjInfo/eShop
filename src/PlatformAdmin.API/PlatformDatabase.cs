using System.Data;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public static class PlatformDatabase
{
    public static void ConfigureMappings() => SqlMapper.AddTypeHandler(new StatusHandler());
    private sealed class StatusHandler : SqlMapper.TypeHandler<byte>
    {
        public override byte Parse(object value) => Convert.ToByte(value);
        public override void SetValue(IDbDataParameter parameter, byte value) { parameter.DbType = DbType.Int16; parameter.Value = (short)value; }
    }

    public static async Task InitializeAsync(IConfiguration configuration, CancellationToken ct)
    {
        ConfigureMappings();
        await using var connection = new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028903)", transaction: transaction, cancellationToken: ct));
        await using var stream = typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.Schema.sql")!;
        using var reader = new StreamReader(stream);
        await connection.ExecuteAsync(new CommandDefinition(await reader.ReadToEndAsync(ct), transaction: transaction, cancellationToken: ct));
        await ListingTemplateLibrary.InitializeAsync(connection, transaction, ct);
        await using var feeAccountingSchema = typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.PlatformFeeAccounting.Schema.sql")!;
        using var feeAccountingReader = new StreamReader(feeAccountingSchema);
        await connection.ExecuteAsync(new CommandDefinition(await feeAccountingReader.ReadToEndAsync(ct), transaction: transaction, cancellationToken: ct));
        await PlatformAdminRepository.InitializeFestivals(connection, transaction, ct);
        await PlatformAdminRepository.InitializeLifeTips(connection, transaction, ct);
        await using var chatSchema=typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.Chat.Schema.sql")!;
        using var chatReader=new StreamReader(chatSchema);
        await connection.ExecuteAsync(new CommandDefinition(await chatReader.ReadToEndAsync(ct),transaction:transaction,cancellationToken:ct));
        await WeatherConfigurationStore.Initialize(connection,transaction,ct);
        await using var businessSchema = typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.ShopBusinessHours.Schema.sql")!;
        using var businessReader = new StreamReader(businessSchema);
        await connection.ExecuteAsync(new CommandDefinition(await businessReader.ReadToEndAsync(ct), transaction: transaction, cancellationToken: ct));
        await using var mapPromotionSchema = typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.ShopMapPromotion.Schema.sql")!;
        using var mapPromotionReader = new StreamReader(mapPromotionSchema);
        await connection.ExecuteAsync(new CommandDefinition(await mapPromotionReader.ReadToEndAsync(ct), transaction: transaction, cancellationToken: ct));
        await using var quotaSchema = typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.QuotaSchema.sql")!;
        using var quotaReader = new StreamReader(quotaSchema);
        await connection.ExecuteAsync(new CommandDefinition(await quotaReader.ReadToEndAsync(ct), transaction: transaction, cancellationToken: ct));
        await using var aiSchema=typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.AiGuidance.Schema.sql")!;
        using var aiReader=new StreamReader(aiSchema);
        await connection.ExecuteAsync(new CommandDefinition(await aiReader.ReadToEndAsync(ct),transaction:transaction,cancellationToken:ct));
        await using var financialSchema=typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.FinancialServices.Schema.sql")!;
        using var financialReader=new StreamReader(financialSchema);
        await connection.ExecuteAsync(new CommandDefinition(await financialReader.ReadToEndAsync(ct),transaction:transaction,cancellationToken:ct));
        await using var communitySchema = typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.CommunityCaptains.Schema.sql")!;
        await using var designSchema=typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.ShopDesign.Schema.sql")!;
        using var designReader=new StreamReader(designSchema);
        await connection.ExecuteAsync(new CommandDefinition(await designReader.ReadToEndAsync(ct),transaction:transaction,cancellationToken:ct));
        using var communityReader = new StreamReader(communitySchema);
        await connection.ExecuteAsync(new CommandDefinition(await communityReader.ReadToEndAsync(ct), transaction: transaction, cancellationToken: ct));
        if (configuration.GetValue<bool>("LocalCommerce:ListingsEnabled"))
            await LocalListings.InitializeAsync(connection, transaction, ct);
        await using var centerSchema = typeof(PlatformDatabase).Assembly.GetManifestResourceStream("PlatformAdmin.API.PlatformResponsibilityCenters.Schema.sql")!;
        using var centerReader = new StreamReader(centerSchema);
        await connection.ExecuteAsync(new CommandDefinition(await centerReader.ReadToEndAsync(ct), transaction: transaction, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.CustomerRole(Name,FreeShipping,TaxExempt,Active,IsSystemRole,SystemName)
            SELECT '平台管理员',false,false,true,true,'PlatformAdministrators'
            WHERE NOT EXISTS(SELECT 1 FROM dbo.CustomerRole WHERE SystemName IN ('Administrators','PlatformAdministrators'));
            INSERT INTO dbo.CustomerRole(Name,FreeShipping,TaxExempt,Active,IsSystemRole,SystemName)
            SELECT '店铺管理员',false,false,true,true,'ShopAdministrators'
            WHERE NOT EXISTS(SELECT 1 FROM dbo.CustomerRole WHERE SystemName='ShopAdministrators');
            INSERT INTO dbo.ShopStorage(Name) SELECT '默认仓储' WHERE NOT EXISTS(SELECT 1 FROM dbo.ShopStorage);
            INSERT INTO dbo.Store(Name,Url,SslEnabled,DisplayOrder) SELECT '平台','',false,0 WHERE NOT EXISTS(SELECT 1 FROM dbo.Store);
            INSERT INTO dbo.ShopCategory(Name,SubjectToAcl,LimitedToStores,Published,Deleted,DisplayOrder,CreatedOnUtc,UpdatedOnUtc)
            SELECT '综合店铺',false,false,true,false,0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP WHERE NOT EXISTS(SELECT 1 FROM dbo.ShopCategory);
            INSERT INTO dbo.PlatformMessageSettings(Id,MaxAttachmentBytes) VALUES(1,5242880) ON CONFLICT DO NOTHING;
            """, transaction: transaction, cancellationToken: ct));
        if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.Shop WHERE OwnerId IS NOT NULL GROUP BY OwnerId HAVING count(*)>1);", transaction:transaction,cancellationToken:ct)))
            throw new InvalidOperationException("存在一名客户拥有多家店铺的旧数据，请先核对店主归属再升级；系统不会自动删除或转移店铺。");
        await connection.ExecuteAsync(new CommandDefinition(
            "CREATE UNIQUE INDEX IF NOT EXISTS UX_Shop_OneOwner ON dbo.Shop(OwnerId);",transaction:transaction,cancellationToken:ct));
        await CurrencyDisplaySeed.EnsureAsync(connection,transaction,ct);
        await transaction.CommitAsync(ct);
    }
}
