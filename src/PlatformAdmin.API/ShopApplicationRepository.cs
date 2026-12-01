using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private const string ApplicationSelect = """
        SELECT a.Id,a.ApplicantSubject,a.Name,a.ContactName,a.Phone,a.Description,a.Status,a.ReviewNote,
               a.OwnerGlobalPersonId,a.ShopId,a.CreatedOnUtc,a.ReviewedOnUtc,
               s.DatabaseProvisioningStatus,s.DatabaseName,a.CategoryId,a.Location,a.Latitude,a.Longitude,a.HostingMode,a.AgreementVersion,c.Name AS CategoryName,
               CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ShopApplicationImage i WHERE i.ApplicationId=a.Id AND i.Kind='logo') THEN 1 ELSE 0 END AS boolean) AS HasLogo,
               CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ShopApplicationImage i WHERE i.ApplicationId=a.Id AND i.Kind='license') THEN 1 ELSE 0 END AS boolean) AS HasBusinessLicense,
               CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.ShopApplicationImage i WHERE i.ApplicationId=a.Id AND i.Kind='storefront') THEN 1 ELSE 0 END AS boolean) AS HasStorefront,
               CAST(CASE WHEN g.ApplicationId IS NULL THEN 0 ELSE 1 END AS boolean) AS HasAgreementSigning,
               g.SignerName AS AgreementSignerName,g.SignedOnUtc AS AgreementSignedOnUtc,
               CAST(CASE WHEN g.SignaturePng IS NULL THEN 0 ELSE 1 END AS boolean) AS HasAgreementSignature,
               CAST(CASE WHEN g.SignedFile IS NULL THEN 0 ELSE 1 END AS boolean) AS HasSignedAgreementFile,a.ExternalUrl
        FROM dbo.ShopApplication a LEFT JOIN dbo.Shop s ON s.Id=a.ShopId LEFT JOIN dbo.ShopCategory c ON c.Id=a.CategoryId LEFT JOIN dbo.ShopApplicationAgreementSigning g ON g.ApplicationId=a.Id
        """;

    public async Task<ShopApplicationSummary> GetApplicationAsync(Guid id, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return await connection.QuerySingleOrDefaultAsync<ShopApplicationSummary>(new CommandDefinition(
            ApplicationSelect + " WHERE a.Id=@id;", new { id }, cancellationToken: ct))
            ?? throw new ShopRegistrationException("申请不存在。", 404);
    }

    public async Task<List<ShopApplicationSummary>> GetApplicationsAsync(string? subject, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        var rows = await connection.QueryAsync<ShopApplicationSummary>(new CommandDefinition(
            ApplicationSelect + " WHERE (@subject IS NULL OR a.ApplicantSubject=@subject) ORDER BY a.CreatedOnUtc DESC;", new { subject }, cancellationToken: ct));
        var result=rows.AsList();
        for(var i=0;i<result.Count;i++)if(result[i].HostingMode=="self"&&result[i].ShopId is {} shop)
            result[i]=result[i] with{Deployment=await GetDeploymentAsync(shop,ct)};
        return result;
    }

    public async Task<ShopApplicationSummary> SubmitApplicationAsync(string subject, SubmitShopApplicationRequest request, CancellationToken ct)
    {
        ShopApplicationValidation.Validate(request);
        if (request.CategoryId.HasValue && !await IsApplicationCategoryAsync(request.CategoryId.Value, ct))
            throw new ShopRegistrationException("所选店铺分类不存在或已停用，请刷新后重选。", 400);
        if (request.AgreementVersion is not null and not "template-v1"
            && (!Guid.TryParse(request.AgreementVersion,out var version) || await GetAgreementAsync(version,ct) is null))
            throw new ShopRegistrationException("协议版本不存在，请刷新协议后重新提交。", 400);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = (NpgsqlTransaction)await connection.BeginTransactionAsync(ct);
        await LockApplicationAsync(connection, transaction, "submit:" + subject, ct);
        var existing = await connection.QuerySingleOrDefaultAsync<ShopApplicationSummary>(new CommandDefinition(
            ApplicationSelect + " WHERE a.Id=@id;", new { request.Id }, transaction, cancellationToken: ct));
        if (existing is not null)
        {
            if (existing.ApplicantSubject != subject) throw new ShopRegistrationException("申请标识已使用，请刷新页面。", 409);
            if (existing.Name != request.Name.Trim() || existing.ContactName != request.ContactName.Trim()
                || existing.Phone != request.Phone.Trim() || existing.Description != request.Description.Trim()
                || existing.CategoryId != request.CategoryId || existing.Location != request.Location.Trim()
                || existing.Latitude != request.Latitude || existing.Longitude != request.Longitude
                || existing.HostingMode != request.HostingMode || existing.AgreementVersion != request.AgreementVersion
                || (existing.ExternalUrl??"") != (request.ExternalUrl?.Trim()??""))
                throw new ShopRegistrationException("这次申请已提交，请刷新查看原申请；修改资料后请使用新的申请。", 409);
            await VerifyApplicationImagesAsync(connection,transaction,request,ct);
            await VerifyAgreementSigningAsync(connection,transaction,request,ct);
            await transaction.CommitAsync(ct);
            return existing;
        }
        await CheckDraftRevisionAsync(connection,transaction,subject,request,ct);
        if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.Shop s WHERE s.OwnerSubject=@subject
                OR EXISTS(SELECT 1 FROM dbo.ShopApplication a WHERE a.ShopId=s.Id AND a.ApplicantSubject=@subject AND a.Status IN (1,2)));
            """,new{subject},transaction,cancellationToken:ct)))
            throw new ShopRegistrationException("您已是一家店铺的店主，不能再申请第二家店铺。",409);
        if (await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT CAST(COUNT(*) AS integer) FROM dbo.ShopApplication WHERE ApplicantSubject=@subject AND Status IN (0,1);", new { subject }, transaction, cancellationToken: ct)) > 0)
            throw new ShopRegistrationException("您已有待处理的申请，请刷新申请状态。", 409);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopApplication(Id,ApplicantSubject,Name,ContactName,Phone,Description,CategoryId,Location,Latitude,Longitude,HostingMode,AgreementVersion,ExternalUrl)
            VALUES(@Id,@subject,@name,@contactName,@phone,@description,@CategoryId,@Location,@Latitude,@Longitude,@HostingMode,@AgreementVersion,@externalUrl);
            """, new { request.Id, subject, name = request.Name.Trim(), contactName = request.ContactName.Trim(), phone = request.Phone.Trim(), description = request.Description.Trim(), request.CategoryId, Location = request.Location.Trim(), request.Latitude, request.Longitude, request.HostingMode, request.AgreementVersion, externalUrl=string.IsNullOrWhiteSpace(request.ExternalUrl)?null:request.ExternalUrl.Trim() }, transaction, cancellationToken: ct));
        await SaveApplicationImagesAsync(connection,transaction,request,ct);
        await SaveAgreementSigningAsync(connection,transaction,subject,request,ct);
        await DeleteSubmittedDraftAsync(connection,transaction,subject,request,ct);
        var result = await connection.QuerySingleAsync<ShopApplicationSummary>(new CommandDefinition(
            ApplicationSelect + " WHERE a.Id=@id;", new { request.Id }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<ShopApplicationSummary> ReviewApplicationAsync(Guid id, Guid reviewer, ReviewShopApplicationRequest request, bool approve, CancellationToken ct,ResolvedShopOwner? resolvedOwner=null)
    {
        if (request.Note?.Length > 2000) throw new ShopRegistrationException("审核说明最多 2000 字。", 400);
        if (!approve && string.IsNullOrWhiteSpace(request.Note)) throw new ShopRegistrationException("请填写拒绝原因。", 400);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = (NpgsqlTransaction)await connection.BeginTransactionAsync(ct);
        await LockApplicationAsync(connection, transaction, id.ToString("D"), ct);
        var application = await connection.QuerySingleOrDefaultAsync<ShopApplicationSummary>(new CommandDefinition(
            ApplicationSelect + " WHERE a.Id=@id;", new { id }, transaction, cancellationToken: ct))
            ?? throw new ShopRegistrationException("申请不存在。", 404);
        // Approval retries return the originally linked shop, never register a second one.
        if (approve && application.Status is 0 or 1)
            ShopApplicationValidation.RequireCoordinates(application.Latitude, application.Longitude);
        if (approve && application.Status is 1 or 2)
        {
            await transaction.CommitAsync(ct);
            return application;
        }
        if (application.Status != 0) throw new ShopRegistrationException("该申请已审核，请刷新状态。", 409);
        int? shopId = null;
        Guid? owner = null;
        if (approve)
        {
            var shop = request.Shop ?? throw new ShopRegistrationException("请补齐新建店资料。", 400);
            // Platform access always uses its own proxy route and assigned internal identifier.
            // Any external route supplied in the application is informational only.
            shop=shop with{Url=$"shop-{application.Id:N}",SslEnabled=false,SecureUrl="",Hosts=""};
            ValidateRegistrationRequest(shop,requireAddress:false);
            var validReferences=await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.ShopCategory WHERE Id=@ShopCategoryId AND Published=true AND Deleted=false AND LTRIM(RTRIM(Name))<>'')
                AND EXISTS(SELECT 1 FROM dbo.ShopStorage WHERE Id=@StorageId AND LTRIM(RTRIM(Name))<>'') THEN 1 ELSE 0 END;
                """,shop,transaction,cancellationToken:ct));
            if(validReferences!=1)throw new ShopRegistrationException("所选店铺分类或仓储已不可用，请刷新后重新选择。",400);
            if (application.CategoryId.HasValue && application.CategoryId != shop.ShopCategoryId)
                throw new ShopRegistrationException("新建店分类必须与申请分类一致。", 400);
            owner = shop.OwnerGlobalPersonId;
            await LockApplicationAsync(connection,transaction,"owner:"+owner,ct);
            if(resolvedOwner is not null)
            {
                if(resolvedOwner.GlobalPersonId!=owner||string.IsNullOrWhiteSpace(resolvedOwner.UserName)||resolvedOwner.UserName.Length>1000)
                    throw new ShopRegistrationException("申请人身份服务返回的数据无效，请重试。",409);
                var matches=await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT CAST(COUNT(*) AS integer) FROM dbo.Person WHERE PersonGuid=@owner;",new{owner},transaction,cancellationToken:ct));
                if(matches>1)throw new ShopRegistrationException("申请人内部身份存在重复记录，请平台维护人员核对。",409);
                if(matches==0)
                    await connection.ExecuteAsync(new CommandDefinition("""
                        INSERT INTO dbo.Person(PersonGuid,Username,PasswordFormatId,IsTaxExempt,Active,Deleted,Star,IsSystemAccount,CreatedOnUtc,LastActivityDateUtc)
                        VALUES(@owner,@username,1,false,true,false,0,false,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP);
                        """,new{owner,username=resolvedOwner.UserName},transaction,cancellationToken:ct));
            }
            var person = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
                "SELECT Id FROM dbo.Person WHERE PersonGuid=@owner AND Active=true AND Deleted=false;", new { owner }, transaction, cancellationToken: ct))
                ?? throw new ShopRegistrationException("申请人的内部客户记录不存在或已停用，无法开店。", 400);
            var role = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
                "SELECT Id FROM dbo.CustomerRole WHERE SystemName='ShopAdministrators' AND Active=true;", transaction: transaction, cancellationToken: ct))
                ?? throw new ShopRegistrationException("平台尚未配置启用的店铺管理员角色。", 409);
            // Serialize grants shared by different applications for the same owner.
            await LockApplicationAsync(connection, transaction, "owner:" + owner, ct);
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.PersonRoles(Person_Id,CustomerRole_Id) VALUES(@person,@role) ON CONFLICT DO NOTHING;
                """, new { person, role }, transaction, cancellationToken: ct));
            // The reviewed application location is authoritative; never link an unrelated address selected by the client.
            var addressId=await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO dbo.Address(Address1,CreatedOnUtc) VALUES(@location,CURRENT_TIMESTAMP) RETURNING Id;
                """,new{location=application.Location},transaction,cancellationToken:ct));
            shop=shop with{AddressId=addressId};
            shopId = await RegisterShopInTransactionAsync(shop, connection, transaction, ct);
        }
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.Shop SET OwnerSubject=@subject WHERE Id=@shopId;
            UPDATE dbo.ShopApplication SET Status=@status,ShopId=@shopId,OwnerGlobalPersonId=@owner,
                ReviewNote=@note,ReviewerGlobalPersonId=@reviewer,ReviewedOnUtc=CURRENT_TIMESTAMP WHERE Id=@id;
            """, new { id, subject=application.ApplicantSubject, status = approve ? 1 : 3, shopId, owner, note = request.Note?.Trim(), reviewer }, transaction, cancellationToken: ct));
        var result = await connection.QuerySingleAsync<ShopApplicationSummary>(new CommandDefinition(
            ApplicationSelect + " WHERE a.Id=@id;", new { id }, transaction, cancellationToken: ct));
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task CompleteApplicationAuthorizationAsync(Guid id, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            WITH activated AS (
                UPDATE dbo.ShopApplication SET Status=2 WHERE Id=@id AND Status=1
                RETURNING Id, ShopId, HostingMode
            )
            UPDATE dbo.Shop s SET CoverImageUrl='/platform-admin-api/api/shops/' || s.Id || '/cover'
            FROM activated a
            WHERE s.Id=a.ShopId AND a.HostingMode='platform' AND s.CoverImageUrl IS NULL
                AND EXISTS (SELECT 1 FROM dbo.ShopApplicationImage i WHERE i.ApplicationId=a.Id AND i.Kind='storefront');
            """, new { id }, cancellationToken: ct));
    }

    private static async Task LockApplicationAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string key, CancellationToken ct)
    {
        var result = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            SET LOCAL lock_timeout='10s';
            SELECT 0 FROM pg_advisory_xact_lock(hashtextextended(@resource,0));
            """, new { resource = "ShopApplication:" + key }, transaction, cancellationToken: ct));
        if (result < 0) throw new ShopRegistrationException("申请正在处理中，请稍后重试。", 409);
    }
}
