using Dapper;
using Microsoft.Data.SqlClient;

namespace eShop.PlatformAdmin.API;

public sealed class PlatformAdminRepository(IConfiguration configuration)
{
    private readonly string _connectionString = configuration.GetConnectionString("platformdb")
        ?? throw new InvalidOperationException("Connection string 'platformdb' is required.");

    public async Task<IReadOnlyList<PlatformCustomerSummary>> GetCustomersAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT p.Id, p.PersonGuid, p.Username, p.Email, p.Active, p.Deleted,
              CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.Shop s WHERE s.OwnerId=p.Id)
                 OR EXISTS (SELECT 1 FROM dbo.[Order] o WHERE o.PersonId=p.Id)
                 OR EXISTS (SELECT 1 FROM dbo.PersonAddresses pa WHERE pa.Person_Id=p.Id)
                 OR EXISTS (SELECT 1 FROM dbo.ShoppingCartItem sci WHERE sci.Customer_Id=p.Id)
              THEN 1 ELSE 0 END) AS HasEntities
            FROM dbo.Person p ORDER BY p.Id;
            """;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<PlatformCustomerSummary>(new CommandDefinition(sql, cancellationToken: cancellationToken));
        return rows.AsList();
    }

    public async Task<bool> SetCustomerStatusAsync(Guid personGuid, bool active, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE dbo.Person SET Active=@active, Deleted=0 WHERE PersonGuid=@personGuid AND LOWER(Username) <> N'admin';";
        await using var connection = new SqlConnection(_connectionString);
        return await connection.ExecuteAsync(new CommandDefinition(sql, new { personGuid, active }, cancellationToken: cancellationToken)) > 0;
    }

    public async Task<CustomerDeleteResult> DeleteCustomerAsync(Guid personGuid, Guid actorPersonGuid, CancellationToken cancellationToken)
    {
        const string guardSql = """
            SELECT p.Id, p.PersonGuid,
              CONVERT(bit, CASE WHEN p.IsSystemAccount=1 OR LOWER(p.Username)=N'admin'
                OR EXISTS (SELECT 1 FROM dbo.PersonRoles pr JOIN dbo.CustomerRole r ON r.Id=pr.CustomerRole_Id WHERE pr.Person_Id=p.Id AND r.SystemName=N'PlatformAdministrators')
              THEN 1 ELSE 0 END) AS IsSystemAccount,
              CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.Shop s WHERE s.OwnerId=p.Id)
                 OR EXISTS (SELECT 1 FROM dbo.[Order] o WHERE o.PersonId=p.Id)
                 OR EXISTS (SELECT 1 FROM dbo.PersonAddresses pa WHERE pa.Person_Id=p.Id)
                 OR EXISTS (SELECT 1 FROM dbo.ShoppingCartItem sci WHERE sci.Customer_Id=p.Id)
              THEN 1 ELSE 0 END) AS HasEntities
            FROM dbo.Person p WHERE p.PersonGuid=@personGuid;
            """;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<CustomerDeleteCheck>(new CommandDefinition(guardSql, new { personGuid }, cancellationToken: cancellationToken));
        if (row is null) return new CustomerDeleteResult(false, false, "客户不存在。");
        if (row.PersonGuid == actorPersonGuid) return new CustomerDeleteResult(false, true, "平台管理员不能删除自身。");
        if (row.IsSystemAccount) return new CustomerDeleteResult(false, true, "不能删除系统账户。");
        if (row.HasEntities) return new CustomerDeleteResult(false, true, "客户存在店铺、订单、地址或购物车实体，只能停用客户。");
        var deleted = await connection.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.Person WHERE Id=@id;", new { row.Id }, cancellationToken: cancellationToken)) > 0;
        return new CustomerDeleteResult(deleted, false, deleted ? "客户已删除。" : "客户删除失败。");
    }

    public async Task<bool> IsPlatformAdminAsync(Guid globalPersonId, CancellationToken cancellationToken)
    {
        if (globalPersonId == Guid.Empty)
            return false;

        const string sql = """
            SELECT CASE WHEN EXISTS (
                SELECT 1
                FROM dbo.Person p
                JOIN dbo.PersonRoles pr ON pr.Person_Id = p.Id
                JOIN dbo.CustomerRole r ON r.Id = pr.CustomerRole_Id
                WHERE p.PersonGuid = @globalPersonId
                  AND p.Active = 1
                  AND p.Deleted = 0
                  AND r.Active = 1
                  AND r.SystemName IN (N'Administrators', N'PlatformAdministrators')
            ) THEN CONVERT(bit, 1) ELSE CONVERT(bit, 0) END;
            """;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            sql, new { globalPersonId }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<PlatformShopSummary>> GetShopsAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT Id, Name, OwnerId, ShopInstanceKey, DatabaseName,
                   DatabaseProvisioningStatus,
                   CONVERT(bit, CASE WHEN (State & 1) <> 0 THEN 1 ELSE 0 END) AS IsRegistered
            FROM dbo.Shop
            ORDER BY Name, Id;
            """;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<PlatformShopSummary>(
            new CommandDefinition(sql, cancellationToken: cancellationToken));
        return rows.AsList();
    }

    public async Task<PlatformShopSummary?> GetShopAsync(int shopId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT Id, Name, OwnerId, ShopInstanceKey, DatabaseName,
                   DatabaseProvisioningStatus,
                   CONVERT(bit, CASE WHEN (State & 1) <> 0 THEN 1 ELSE 0 END) AS IsRegistered
            FROM dbo.Shop
            WHERE Id = @shopId;
            """;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<PlatformShopSummary>(
            new CommandDefinition(sql, new { shopId }, cancellationToken: cancellationToken));
    }

    public async Task<PlatformShopSummary> RegisterShopAsync(RegisterShopRequest request, CancellationToken cancellationToken)
    {
        ValidateRegistrationRequest(request);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);

        int shopId;
        try
        {
            const string ownerSql = """
                SELECT TOP (1) p.Id
                FROM dbo.Person p
                JOIN dbo.PersonRoles pr ON pr.Person_Id = p.Id
                JOIN dbo.CustomerRole r ON r.Id = pr.CustomerRole_Id
                WHERE p.PersonGuid = @ownerGlobalPersonId
                  AND p.Active = 1
                  AND p.Deleted = 0
                  AND NULLIF(LTRIM(RTRIM(p.Username)), N'') IS NOT NULL
                  AND r.Active = 1
                  AND r.SystemName = N'ShopAdministrators';
                """;
            var ownerId = await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
                ownerSql, request, transaction, cancellationToken: cancellationToken));
            if (ownerId is null)
                throw new ShopRegistrationException("店主不存在，或未启用 ShopAdministrators 角色。", 400);

            const string referenceSql = """
                SELECT
                    CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ShopCategory WHERE Id=@shopCategoryId AND Deleted=0) THEN 1 ELSE 0 END) AS ShopCategoryExists,
                    CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.ShopStorage WHERE Id=@storageId) THEN 1 ELSE 0 END) AS ShopStorageExists,
                    CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.Address WHERE Id=@addressId) THEN 1 ELSE 0 END) AS AddressExists,
                    CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.Store) THEN 1 ELSE 0 END) AS PlatformStoreExists;
                """;
            var references = await connection.QuerySingleAsync<ReferenceChecks>(new CommandDefinition(
                referenceSql, request, transaction, cancellationToken: cancellationToken));
            if (!references.ShopCategoryExists)
                throw new ShopRegistrationException("指定的店铺分类不存在。", 400);
            if (!references.ShopStorageExists)
                throw new ShopRegistrationException("指定的店铺仓储不存在。", 400);
            if (!references.AddressExists)
                throw new ShopRegistrationException("指定的地址不存在。", 400);
            if (!references.PlatformStoreExists)
                throw new ShopRegistrationException("平台 Store 尚未配置，无法注册分店。", 409);

            var lockResult = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource = N'PlatformAdmin.Shop.Url', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000; SELECT @result;",
                transaction: transaction, cancellationToken: cancellationToken));
            if (lockResult < 0)
                throw new ShopRegistrationException("店铺 URL 校验暂时无法获得数据库锁，请稍后重试。", 503);

            const string duplicateSql = """
                SELECT TOP (1) Id, Name
                FROM dbo.Shop
                WHERE Url = @url;
                """;
            var duplicate = await connection.QuerySingleOrDefaultAsync<DuplicateShop>(new CommandDefinition(
                duplicateSql, new { url = request.Url.Trim() }, transaction, cancellationToken: cancellationToken));
            if (duplicate is not null)
                throw new ShopRegistrationException($"店铺 URL 已被店铺 #{duplicate.Id}（{duplicate.Name}）使用。", 409);

            const string insertSql = """
                INSERT dbo.Shop
                    (ShopInstanceKey, Name, State, OwnerId, ShopCategoryId, StorageId,
                     ShortDescription, FullDescription, Url, SslEnabled, SecureUrl, Hosts, AddressId,
                     DatabaseProvisioningStatus)
                OUTPUT inserted.Id
                VALUES
                    (NEWID(), @name, 1, @ownerId, @shopCategoryId, @storageId,
                     @shortDescription, @fullDescription, @url, @sslEnabled, @secureUrl, @hosts, @addressId,
                     0);
                """;
            shopId = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                insertSql, new
                {
                    name = request.Name.Trim(),
                    ownerId,
                    shopCategoryId = request.ShopCategoryId,
                    storageId = request.StorageId,
                    shortDescription = request.ShortDescription,
                    fullDescription = request.FullDescription,
                    url = request.Url.Trim(),
                    sslEnabled = request.SslEnabled,
                    secureUrl = request.SecureUrl,
                    hosts = request.Hosts,
                    addressId = request.AddressId
                }, transaction, cancellationToken: cancellationToken));

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }

        return (await GetShopAsync(shopId, cancellationToken))
            ?? throw new InvalidOperationException("店铺已创建，但读取新记录失败。");
    }

    public async Task MarkProvisioningFailedAsync(int shopId, CancellationToken cancellationToken)
    {
        const string sql = "UPDATE dbo.Shop SET DatabaseProvisioningStatus=3 WHERE Id=@shopId;";
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(sql, new { shopId }, cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<PlatformTemplateSummary>> GetProductTemplatesAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT Id, ProductKey, TemplateKey, TemplateVersion, Name, Published
            FROM dbo.Product
            WHERE ShopId IS NULL AND IsPlatformTemplate = 1 AND Deleted = 0
            ORDER BY Name, Id;
            """;
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<PlatformTemplateSummary>(
            new CommandDefinition(sql, cancellationToken: cancellationToken));
        return rows.AsList();
    }
    private static void ValidateRegistrationRequest(RegisterShopRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 400)
            throw new ShopRegistrationException("店铺名称不能为空且不能超过 400 个字符。", 400);
        if (request.OwnerGlobalPersonId == Guid.Empty)
            throw new ShopRegistrationException("OwnerGlobalPersonId 无效。", 400);
        if (request.ShopCategoryId <= 0 || request.StorageId <= 0 || request.AddressId <= 0)
            throw new ShopRegistrationException("ShopCategoryId、StorageId 和 AddressId 必须为正整数。", 400);
        if (string.IsNullOrWhiteSpace(request.Url) || request.Url.Trim().Length > 400)
            throw new ShopRegistrationException("店铺 URL 不能为空且不能超过 400 个字符。", 400);
        if (!string.IsNullOrWhiteSpace(request.SecureUrl) && request.SecureUrl.Length > 400)
            throw new ShopRegistrationException("SecureUrl 不能超过 400 个字符。", 400);
        if (request.SslEnabled && (!Uri.TryCreate(request.SecureUrl, UriKind.Absolute, out var secureUri)
            || secureUri.Scheme != Uri.UriSchemeHttps))
            throw new ShopRegistrationException("启用 SSL 时，SecureUrl 必须是 HTTPS 地址。", 400);
        if (!string.IsNullOrWhiteSpace(request.Hosts) && request.Hosts.Length > 1000)
            throw new ShopRegistrationException("Hosts 不能超过 1000 个字符。", 400);
    }
}

public sealed record RegisterShopRequest(
    string Name,
    Guid OwnerGlobalPersonId,
    int ShopCategoryId,
    int StorageId,
    int AddressId,
    string Url,
    bool SslEnabled = false,
    string? SecureUrl = null,
    string? Hosts = null,
    string? ShortDescription = null,
    string? FullDescription = null);

public sealed class ShopRegistrationException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

internal sealed record ReferenceChecks(bool ShopCategoryExists, bool ShopStorageExists, bool AddressExists, bool PlatformStoreExists);
internal sealed record DuplicateShop(int Id, string Name);

public sealed record PlatformShopSummary(
    int Id,
    string Name,
    int OwnerId,
    Guid ShopInstanceKey,
    string? DatabaseName,
    byte DatabaseProvisioningStatus,
    bool IsRegistered);

public sealed record PlatformTemplateSummary(
    int Id,
    Guid ProductKey,
    Guid? TemplateKey,
    int TemplateVersion,
    string Name,
    bool Published);
