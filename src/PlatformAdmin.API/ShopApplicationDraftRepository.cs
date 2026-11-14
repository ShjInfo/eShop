using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private static readonly JsonSerializerOptions DraftJson = new(JsonSerializerDefaults.Web);
    public async Task<ShopApplicationDraft> GetApplicationDraftAsync(string subject,CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        var row = await connection.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition(
            "SELECT Revision,UpdatedOnUtc,Payload FROM dbo.ShopApplicationDraft WHERE ApplicantSubject=@subject;",new {subject},cancellationToken:ct));
        return row is null ? new(0,null,null) : ReadDraft(row);
    }
    private static ShopApplicationDraft ReadDraft(DraftRow row) => new(row.Revision,DateTime.SpecifyKind(row.UpdatedOnUtc,DateTimeKind.Utc),JsonSerializer.Deserialize<ShopApplicationDraftData>(row.Payload,DraftJson));

    public async Task<ShopApplicationDraft> SaveApplicationDraftAsync(string subject,SaveShopApplicationDraftRequest request,CancellationToken ct)
    {
        ValidateDraft(request);
        var payload = JsonSerializer.Serialize(request.Data,DraftJson);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        await using var connection = new NpgsqlConnection(_connectionString); await connection.OpenAsync(ct);
        await using var transaction = (NpgsqlTransaction)await connection.BeginTransactionAsync(ct);
        await LockApplicationAsync(connection,transaction,"submit:"+subject,ct);
        var existing = await connection.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition(
            "SELECT Revision,UpdatedOnUtc,Payload,LastSaveId,PayloadHash FROM dbo.ShopApplicationDraft WHERE ApplicantSubject=@subject;",new {subject},transaction,cancellationToken:ct));
        if (existing?.LastSaveId == request.SaveId)
        {
            if (!CryptographicOperations.FixedTimeEquals(hash,existing.PayloadHash)) throw new ShopRegistrationException("本次保存已完成，但内容已改变。请重新打开草稿核对后再保存。",409);
            await transaction.CommitAsync(ct); return ReadDraft(existing);
        }
        if ((existing?.Revision ?? 0) != request.ExpectedRevision)
            throw new ShopRegistrationException("后台草稿已有更新，为避免覆盖未保存。请先保留当前内容，再重新打开申请页核对最新草稿。",409);
        if (await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT CAST(COUNT(*) AS integer) FROM dbo.ShopApplication WHERE ApplicantSubject=@subject AND Status IN (0,1);",new {subject},transaction,cancellationToken:ct)) > 0)
            throw new ShopRegistrationException("您已有待处理的正式申请，请查看“我的申请”。",409);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopApplicationDraft(ApplicantSubject,RequestId,Payload,Revision,LastSaveId,PayloadHash)
            VALUES(@subject,@RequestId,@payload,1,@SaveId,@hash)
            ON CONFLICT(ApplicantSubject) DO UPDATE SET RequestId=EXCLUDED.RequestId,Payload=EXCLUDED.Payload,
                Revision=dbo.ShopApplicationDraft.Revision+1,LastSaveId=EXCLUDED.LastSaveId,PayloadHash=EXCLUDED.PayloadHash,UpdatedOnUtc=CURRENT_TIMESTAMP;
            """,new {subject,request.Data.RequestId,payload,request.SaveId,hash},transaction,cancellationToken:ct));
        var row = await connection.QuerySingleAsync<DraftRow>(new CommandDefinition("SELECT Revision,UpdatedOnUtc,Payload FROM dbo.ShopApplicationDraft WHERE ApplicantSubject=@subject;",new {subject},transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct); return ReadDraft(row);
    }

    private static void ValidateDraft(SaveShopApplicationDraftRequest request)
    {
        if (request.SaveId == Guid.Empty || request.ExpectedRevision < 0 || request.Data is not { } data || data.RequestId == Guid.Empty)
            throw new ShopRegistrationException("草稿保存标识无效。",400);
        // Drafts intentionally do not require application fields, consent or signing files.
        if (data.Name?.Length > 400 || data.ContactName?.Length > 200 || data.Phone?.Length > 50 || data.Description?.Length > 4000
            || data.Location?.Length > 500 || data.CategoryName?.Length > 400 || data.AgreementName?.Length > 200 || data.AgreementVersion?.Length > 100
            || data.ExternalUrl?.Length > 400
            || data.AgreementSigning?.SignerName?.Length > 200 || data.HostingIndex is < -1 or > 1)
            throw new ShopRegistrationException("草稿内容超过长度限制，请缩短后保存。",400);
        if (data.Latitude is double lat && (!double.IsFinite(lat) || Math.Abs(lat)>90) || data.Longitude is double lng && (!double.IsFinite(lng) || Math.Abs(lng)>180))
            throw new ShopRegistrationException("草稿坐标无效。",400);
        ShopApplicationImageValidation.Validate(data.Logo); ShopApplicationImageValidation.Validate(data.BusinessLicense); ShopApplicationImageValidation.Validate(data.Storefront);
        if (data.AgreementSigning?.SignaturePng is { } signature)
        {
            if (signature.Length>524288) throw new ShopRegistrationException("签名图片不能超过 512 KB。",400);
            ShopApplicationImageValidation.Validate(new("signature.png",signature));
        }
        if (data.AgreementSigning?.SignedFile is { } file)
            ShopAgreementSigningValidation.ValidateSignedFile(file);
    }

    private static async Task CheckDraftRevisionAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,string subject,SubmitShopApplicationRequest request,CancellationToken ct)
    {
        if (request.DraftRevision is not long expected) return;
        var revision = await connection.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT Revision FROM dbo.ShopApplicationDraft WHERE ApplicantSubject=@subject;",new {subject},transaction,cancellationToken:ct));
        if ((revision ?? 0) != expected) throw new ShopRegistrationException("后台草稿已更新，请先保留当前内容，重新打开申请页核对最新版本后再提交。",409);
    }
    private static Task DeleteSubmittedDraftAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,string subject,SubmitShopApplicationRequest request,CancellationToken ct)
        => connection.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.ShopApplicationDraft WHERE ApplicantSubject=@subject AND RequestId=@Id AND (@DraftRevision IS NULL OR Revision=@DraftRevision);",new {subject,request.Id,request.DraftRevision},transaction,cancellationToken:ct));
    private sealed class DraftRow
    {
        public long Revision { get; set; }
        public DateTime UpdatedOnUtc { get; set; }
        public string Payload { get; set; } = "";
        public Guid LastSaveId { get; set; }
        public byte[] PayloadHash { get; set; } = [];
    }
}
