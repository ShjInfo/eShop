using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record ManagedShop
{
    public eShop.SelfHosting.DeploymentStatus? Deployment {get;init;}
    public bool IsDisabled { get; init; }
    public string? DisabledReason { get; init; }
    public long StatusRevision { get; init; }
    public DateTime? StatusChangedOnUtc { get; init; }
    public Guid? ApplicationId { get; init; }
    public string? ApplicantSubject { get; init; }
    public string? OwnerSubject { get; init; }
    public byte? ApplicationStatus { get; init; }
    public string? HostingMode { get; init; }
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public int OwnerId { get; init; }
    public string OwnerName { get; init; } = "";
    public int ShopCategoryId { get; init; }
    public string CategoryName { get; init; } = "";
    public Guid? CommunityDistrictId { get; init; }
    public string? CommunityDistrictName { get; init; }
    public int AddressId { get; init; }
    public string Address { get; init; } = "";
    public bool IsOpen { get; init; } = true;
    public int DeliveryRadiusMeters { get; init; } = 3000;
    public bool SupportsPickup { get; init; }
    public decimal? Rating { get; init; }
    public string? CoverImageUrl { get; init; }
    public string? Announcement { get; init; }
    internal string? Phone { get; init; }
    internal string? WeChatId { get; init; }
    internal string? WeChatQrUrl { get; init; }
    internal double? DirectoryLatitude { get; init; }
    internal double? DirectoryLongitude { get; init; }
    internal string? ApplicationDescription { get; init; }
    public int State { get; init; }
    public byte DatabaseProvisioningStatus { get; init; }
    public string? DatabaseName { get; init; }
    public string Url { get; init; } = "";
    public bool SslEnabled { get; init; }
    public string? SecureUrl { get; init; }
    public string? ShortDescription { get; init; }
    public string? FullDescription { get; init; }
    public string ServicePath => HostingMode=="self"?$"/api/self-hosted/shops/{Id}/proxy":$"/api/hosted-shops/{Id}";
}

public sealed partial class PlatformAdminRepository
{
    public async Task<IReadOnlyList<ShopDistrictOption>> GetShopDistrictOptionsAsync(CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        return (await db.QueryAsync<ShopDistrictOption>(new CommandDefinition("SELECT id,document->>'name' name,(document->>'active')::boolean active FROM community.district ORDER BY document->>'name',id",cancellationToken:ct))).AsList();
    }
    public async Task<eShop.ServiceDefaults.OwnedResource> GetShopOwnershipAsync(int shopId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        var person = await connection.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            "SELECT p.PersonGuid FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId WHERE s.Id=@shopId AND s.IsDisabled=false AND p.Active=true AND p.Deleted=false;",
            new { shopId }, cancellationToken: ct));
        return new(person, Active: person.HasValue);
    }
    public async Task<IReadOnlyList<Guid>> GetDisabledShopKeysAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return (await connection.QueryAsync<Guid>(new CommandDefinition("SELECT ShopInstanceKey FROM dbo.Shop WHERE IsDisabled=true;", cancellationToken: ct))).AsList();
    }
    public async Task<IReadOnlyList<ManagedShop>> GetManagedShopsAsync(int? shopId, CancellationToken ct)
    {
        const string sql = """
            SELECT s.Id,s.Name,s.OwnerId,COALESCE(NULLIF(p.Username,''),'所有人信息缺失') AS OwnerName,
                district.id CommunityDistrictId,district.document->>'name' CommunityDistrictName,
                s.ShopCategoryId,COALESCE(NULLIF(c.Name,''),'分类信息缺失') AS CategoryName,
                s.AddressId,COALESCE(NULLIF(LTRIM(RTRIM(CONCAT(a.City,' ',a.Address1,' ',a.Address2))),''),'地址未填写') AS Address,
                s.State,s.DatabaseProvisioningStatus,s.DatabaseName,s.Url,s.SslEnabled,s.SecureUrl,s.ShortDescription,s.FullDescription,
                s.IsDisabled,s.DisabledReason,s.StatusRevision,s.StatusChangedOnUtc,s.OwnerSubject,s.IsOpen,s.DeliveryRadiusMeters,s.SupportsPickup,s.Rating,s.CoverImageUrl,s.Announcement,
                CASE WHEN s.showphone THEN s.phone END Phone,
                CASE WHEN s.showwechat THEN s.wechatid END WeChatId,
                CASE WHEN s.showwechat AND s.wechatqr IS NOT NULL
                     THEN '/platform-admin-api/api/shops/'||s.id||'/contact/qr' END WeChatQrUrl
            FROM dbo.Shop s
            LEFT JOIN dbo.Person p ON p.Id=s.OwnerId
            LEFT JOIN dbo.ShopCategory c ON c.Id=s.ShopCategoryId
            LEFT JOIN dbo.Address a ON a.Id=s.AddressId
            LEFT JOIN community.district district ON district.document->'shops' @> jsonb_build_array(s.id)
            WHERE @shopId IS NULL OR s.Id=@shopId
            ORDER BY s.Name,s.Id;
            """;
        await using var connection = new NpgsqlConnection(_connectionString);
        var rows = (await connection.QueryAsync<ManagedShop>(new CommandDefinition(sql, new { shopId }, cancellationToken: ct))).AsList();
        var applications = await GetApplicationsAsync(null, ct);
        var linked = applications.Where(a => a.ShopId.HasValue).GroupBy(a => a.ShopId!.Value)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(a => a.CreatedOnUtc).ThenByDescending(a => a.Id).First());
        var result = rows.Select(shop => linked.TryGetValue(shop.Id, out var application)
            ? shop with { ApplicationId = application.Id, ApplicantSubject = application.ApplicantSubject, OwnerSubject = application.ApplicantSubject, OwnerName = $"申请人（{application.ApplicantSubject}）", ApplicationStatus = application.Status, HostingMode = application.HostingMode, Deployment=application.Deployment,
                DirectoryLatitude = application.Latitude, DirectoryLongitude = application.Longitude,
                ApplicationDescription = application.Status == 2 ? application.Description : null }
            : shop).ToList();
        if (!shopId.HasValue)
        {
            var registeredIds = rows.Select(shop => shop.Id).ToHashSet();
            result.AddRange(applications.Where(a => !a.ShopId.HasValue || !registeredIds.Contains(a.ShopId.Value))
                .Select(a => new ManagedShop
                {
                    ApplicationId = a.Id, ApplicantSubject = a.ApplicantSubject, OwnerSubject = a.ApplicantSubject, ApplicationStatus = a.Status, HostingMode = a.HostingMode,
                    Name = a.Name, OwnerName = $"申请人（{a.ApplicantSubject}）",
                    ShopCategoryId = a.CategoryId ?? 0, CategoryName = a.CategoryName ?? "未选择分类",
                    Address = string.IsNullOrWhiteSpace(a.Location) ? "地址未填写" : a.Location,
                    FullDescription = a.Description
                }));
        }
        return result.OrderBy(shop => shop.Name, StringComparer.OrdinalIgnoreCase).ThenBy(shop => shop.Id).ThenBy(shop => shop.ApplicationId).ToList();
    }

    public async Task<ManagedShop> SetShopStatusAsync(int shopId, ChangeShopStatusRequest request, Guid actor, CancellationToken ct, string? actorSubject = null)
    {
        var reason = request.Reason?.Trim() ?? "";
        if (request.IsDisabled && string.IsNullOrWhiteSpace(reason)) throw new ShopRegistrationException("请填写停用原因。", 400);
        if (reason.Length > 2000) throw new ShopRegistrationException("停用原因最多 2000 字。", 400);
        if (request.ExpectedRevision < 0 || actor == Guid.Empty) throw new ShopRegistrationException("状态提交信息无效。", 400);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = (NpgsqlTransaction)await connection.BeginTransactionAsync(ct);
        var current = await connection.QuerySingleOrDefaultAsync<ShopStatusRow>(new CommandDefinition(
            "SELECT IsDisabled,DisabledReason,StatusRevision,DatabaseProvisioningStatus,DatabaseName FROM dbo.Shop WHERE Id=@shopId FOR UPDATE;",
            new { shopId }, transaction, cancellationToken: ct)) ?? throw new ShopRegistrationException("店铺不存在或已删除。", 404);
        var unchanged = current.IsDisabled == request.IsDisabled && (!request.IsDisabled || current.DisabledReason == reason);
        var recipient = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT COALESCE((SELECT ApplicantSubject FROM dbo.ShopApplication WHERE ShopId=@shopId ORDER BY CreatedOnUtc DESC LIMIT 1),OwnerSubject) FROM dbo.Shop WHERE Id=@shopId;",
            new { shopId },transaction,cancellationToken:ct));
        if (string.IsNullOrWhiteSpace(recipient)) throw new ShopRegistrationException("店主登录账号尚未关联，无法发送通知。请先完善店主账号。",409);
        if (!unchanged)
        {
            if (current.StatusRevision != request.ExpectedRevision) throw new ShopRegistrationException("店铺状态已被修改，请刷新详情后重新提交。", 409);
            if (current.DatabaseProvisioningStatus == 1) throw new ShopRegistrationException("店铺正在初始化，请等待初始化结束后再修改状态。", 409);
            if (current.DatabaseProvisioningStatus == 2 && !string.IsNullOrWhiteSpace(current.DatabaseName))
            {
                const string runtimeSql = """
                    INSERT INTO dbo.ShopRuntimeStateOutbox(ShopId,DatabaseName,IsActive,Revision)
                    VALUES(@shopId,@databaseName,@active,@revision)
                    ON CONFLICT(ShopId) DO UPDATE SET IsActive=EXCLUDED.IsActive,Revision=EXCLUDED.Revision;
                    """;
                await connection.ExecuteAsync(new CommandDefinition(runtimeSql, new { databaseName = current.DatabaseName, active = !request.IsDisabled, shopId,revision=current.StatusRevision+1 }, transaction, cancellationToken: ct));
            }
            await connection.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.Shop SET IsDisabled=@disabled,DisabledReason=CASE WHEN @disabled=true THEN @reason ELSE DisabledReason END,
                    StatusRevision=StatusRevision+1,StatusChangedOnUtc=CURRENT_TIMESTAMP,StatusChangedBy=@actor WHERE Id=@shopId;
                """, new { disabled = request.IsDisabled, reason, actor, shopId }, transaction, cancellationToken: ct));
        }
        var notificationRevision = unchanged ? current.StatusRevision : current.StatusRevision + 1;
        if (notificationRevision > 0)
        {
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.PlatformPrivateMessage(Id,ThreadId,ShopId,StatusRevision,FromSubject,FromPersonGuid,FromName,ToSubject,ToPersonGuid,Subject,Text)
                SELECT @id,@id,@shopId,@revision,@actorSubject,@actor,'平台',@recipient,NULL,
                    '店铺状态变更通知','您的店铺“'||Name||'”已被平台'||CASE WHEN @disabled THEN '停用。'||chr(10)||'原因：'||@reason
                    ELSE '恢复启用。'||CASE WHEN NULLIF(@previousReason,'') IS NULL THEN '' ELSE chr(10)||'原停用原因：'||@previousReason END END
                FROM dbo.Shop WHERE Id=@shopId ON CONFLICT DO NOTHING;
                """, new { id=Guid.NewGuid(),shopId,revision=notificationRevision,recipient,actorSubject,actor,disabled=request.IsDisabled,reason,previousReason=current.DisabledReason },transaction,cancellationToken:ct));
        }
        await transaction.CommitAsync(ct);
        return (await GetManagedShopsAsync(shopId, ct)).Single();
    }

    private sealed record ShopStatusRow(bool IsDisabled, string? DisabledReason, long StatusRevision, byte DatabaseProvisioningStatus, string? DatabaseName);
}

public sealed record ChangeShopStatusRequest(bool IsDisabled, string? Reason, long ExpectedRevision);
public sealed record ShopDistrictOption(Guid Id,string Name,bool Active);
