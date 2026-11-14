using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopPosQr
{
    private const string Columns = "q.Id,q.QrKey,q.Name,q.Provider,q.MerchantName,q.AccountMask,q.FundAccountId,q.IsDefault,q.IsActive,q.RowVersion,COALESCE(q.UpdatedOnUtc,q.CreatedOnUtc) UpdatedOnUtc";

    internal static async Task<PosQr[]> ListAsync(NpgsqlConnection db, bool owner, CancellationToken ct) =>
        (await db.QueryAsync<PosQr>(Cmd("SELECT " + Columns + """
             FROM dbo.ShopPaymentQr q JOIN dbo.FundAccount a ON a.Id=q.FundAccountId
             WHERE @owner OR (q.IsActive AND a.IsActive AND a.Kind=1) ORDER BY q.IsDefault DESC,q.Id
            """, new { owner }, null, ct))).ToArray();

    internal static async Task<QrImage> ImageAsync(NpgsqlConnection db, long id, bool owner, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<QrImage>(Cmd("""
            SELECT q.Image,q.Mime FROM dbo.ShopPaymentQr q JOIN dbo.FundAccount a ON a.Id=q.FundAccountId
            WHERE q.Id=@id AND (@owner OR (q.IsActive AND a.IsActive AND a.Kind=1))
            """, new { id, owner }, null, ct)) ?? throw NotFound();

    internal static Task<PosQr> SaveAsync(NpgsqlConnection db, Guid actor, long? id, PosQrWrite input, CancellationToken ct) =>
        WriteAsync(db, id, async (tx, current) =>
        {
            if (input.QrKey == Guid.Empty || input.Provider is not ("WeChat" or "Alipay" or "Bank" or "Other") ||
                input.FundAccountId <= 0 || (input.IsDefault && !input.IsActive))
                throw Invalid("收款码配置无效。");
            var normalized = input with { Name = Required(input.Name, 80), MerchantName = Required(input.MerchantName, 120),
                AccountMask = Mask(input.AccountMask) };
            if (normalized.Image is not null || normalized.Mime is not null || current is null)
                ValidateImage(normalized.Image, normalized.Mime);
            var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { actor, normalized })));
            var key = input.QrKey.ToString("N");
            if (id is null && await db.QuerySingleOrDefaultAsync<Replay>(Cmd("""
                SELECT RequestHash,ResultJson::text ResultJson FROM dbo.ShopOperationRequest
                WHERE Operation='PosQrCreate' AND RequestKey=@key
                """, new { key }, tx, ct)) is { } replay)
            {
                if (replay.RequestHash != hash)
                    throw new ShopOperationException("二维码键已用于不同请求。", 409, "duplicate_request");
                return JsonSerializer.Deserialize<PosQr>(replay.ResultJson)!;
            }

            if (current is not null)
            {
                CheckVersion(current, input.RowVersion);
                if (current.QrKey != input.QrKey)
                    throw Invalid("二维码标识不可变更。");
            }
            await RequireBankAsync(db, tx, input.FundAccountId, ct);
            if (input.IsDefault)
                await ClearDefaultAsync(db, tx, actor, id, ct);

            var args = new { id, actor, normalized.QrKey, normalized.Name, normalized.Provider, normalized.MerchantName,
                normalized.AccountMask, normalized.FundAccountId, normalized.Image, normalized.Mime, normalized.IsDefault, normalized.IsActive };
            var sql = current is null ? """
                INSERT INTO dbo.ShopPaymentQr AS q(QrKey,Name,Provider,MerchantName,AccountMask,FundAccountId,Image,Mime,IsDefault,IsActive,CreatedBy)
                VALUES(@QrKey,@Name,@Provider,@MerchantName,@AccountMask,@FundAccountId,@Image,@Mime,@IsDefault,@IsActive,@actor)
                """ : """
                UPDATE dbo.ShopPaymentQr q SET Name=@Name,Provider=@Provider,MerchantName=@MerchantName,AccountMask=@AccountMask,
                    FundAccountId=@FundAccountId,Image=COALESCE(@Image,q.Image),Mime=COALESCE(@Mime,q.Mime),IsDefault=@IsDefault,
                    IsActive=@IsActive,RowVersion=q.RowVersion+1,UpdatedBy=@actor,UpdatedOnUtc=clock_timestamp() WHERE q.Id=@id
                """;
            var saved = await db.QuerySingleAsync<PosQr>(Cmd(sql + " RETURNING " + Columns, args, tx, ct));
            if (id is null)
                await db.ExecuteAsync(Cmd("""
                    INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash,ResultJson)
                    VALUES('PosQrCreate',@key,@hash,CAST(@json AS jsonb))
                    """, new { key, hash, json = JsonSerializer.Serialize(saved) }, tx, ct));
            await AuditAsync(db, tx, actor, id is null ? "Create" : "Update", current, saved, ct);
            return saved;
        }, ct);

    internal static Task<PosQr> ToggleAsync(NpgsqlConnection db, Guid actor, long id, bool setDefault, PosQrState input, CancellationToken ct) =>
        WriteAsync(db, id, async (tx, current) =>
        {
            var qr = current!;
            CheckVersion(qr, input.RowVersion);
            var active = setDefault ? qr.IsActive : input.Value;
            var isDefault = setDefault ? input.Value : qr.IsDefault && active;
            if (isDefault && !active)
                throw Invalid("请先启用收款码。");
            if (active)
                await RequireBankAsync(db, tx, qr.FundAccountId, ct);
            if (isDefault)
                await ClearDefaultAsync(db, tx, actor, id, ct);
            var updated = await db.QuerySingleAsync<PosQr>(Cmd("""
                UPDATE dbo.ShopPaymentQr q SET IsActive=@active,IsDefault=@isDefault,RowVersion=q.RowVersion+1,
                    UpdatedBy=@actor,UpdatedOnUtc=clock_timestamp() WHERE q.Id=@id RETURNING
                """ + " " + Columns, new { active, isDefault, actor, id }, tx, ct));
            await AuditAsync(db, tx, actor, setDefault ? "Default" : "Active", qr, updated, ct);
            return updated;
        }, ct);

    private static async Task<PosQr> WriteAsync(NpgsqlConnection db, long? id,
        Func<NpgsqlTransaction, PosQr?, Task<PosQr>> write, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        await db.ExecuteAsync(Cmd("SELECT pg_advisory_xact_lock(751028909)", null, tx, ct));
        var current = id is null ? null : await db.QuerySingleOrDefaultAsync<PosQr>(Cmd(
            "SELECT " + Columns + " FROM dbo.ShopPaymentQr q WHERE q.Id=@id", new { id }, tx, ct)) ?? throw NotFound();
        var result = await write(tx, current);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task ClearDefaultAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, long? id, CancellationToken ct)
    {
        var old = await db.QuerySingleOrDefaultAsync<PosQr>(Cmd("SELECT " + Columns +
            " FROM dbo.ShopPaymentQr q WHERE q.IsDefault AND q.Id IS DISTINCT FROM @id", new { id }, tx, ct));
        if (old is null)
            return;
        var cleared = await db.QuerySingleAsync<PosQr>(Cmd("""
            UPDATE dbo.ShopPaymentQr q SET IsDefault=false,RowVersion=q.RowVersion+1,UpdatedBy=@actor,
                UpdatedOnUtc=clock_timestamp() WHERE q.Id=@Id RETURNING
            """ + " " + Columns, new { actor, old.Id }, tx, ct));
        await AuditAsync(db, tx, actor, "Default", old, cleared, ct);
    }

    private static async Task RequireBankAsync(NpgsqlConnection db, NpgsqlTransaction tx, long account, CancellationToken ct)
    {
        if (await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            SELECT Id FROM dbo.FundAccount WHERE Id=@account AND Kind=1 AND IsActive FOR SHARE
            """, new { account }, tx, ct)) is null)
            throw Invalid("请选择本店启用的银行账户。");
    }

    internal static async Task RequireSelectedAsync(NpgsqlConnection db, NpgsqlTransaction tx, long id, long account, CancellationToken ct)
    {
        if (await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            SELECT Id FROM dbo.ShopPaymentQr WHERE Id=@id AND FundAccountId=@account AND IsActive FOR SHARE
            """, new { id, account }, tx, ct)) is null)
            throw NotFound();
    }

    private static Task AuditAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, string action, PosQr? before, PosQr after, CancellationToken ct) =>
        ShopAuditWriter.WriteAsync(db, tx, "ShopPaymentQr", after.QrKey, action, actor, before, after, ct);

    private static void CheckVersion(PosQr qr, long version)
    {
        if (qr.RowVersion != version)
            throw new ShopOperationException("收款码已更新，请刷新后重试。", 409, "stale_version");
    }

    private static string Required(string? value, int maximum) =>
        value?.Trim() is { Length: > 0 } clean && clean.Length <= maximum && !clean.Any(char.IsControl)
            ? clean : throw Invalid("名称或商户名无效。");

    private static string Mask(string? value) =>
        value?.Trim() is { Length: 4 } mask && mask.All(char.IsAsciiDigit)
            ? mask : throw Invalid("只填写账户末四位数字。");

    private static void ValidateImage(byte[]? bytes, string? mime)
    {
        if (bytes is not { Length: >= 24 and <= 262144 })
            throw Invalid("图片须为不超过 256 KB 的 PNG 或 JPEG。");
        var data = bytes.AsSpan();
        var png = data[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
            data.Slice(12, 4).SequenceEqual("IHDR"u8) && data[^8..^4].SequenceEqual("IEND"u8);
        var jpeg = data[..3].SequenceEqual(new byte[] { 255, 216, 255 }) && data[^2..].SequenceEqual(new byte[] { 255, 217 });
        if (!(png && mime == "image/png") && !(jpeg && mime == "image/jpeg"))
            throw Invalid("图片内容必须与 PNG 或 JPEG 格式一致。");
    }

    private static CommandDefinition Cmd(string sql, object? args, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);
    private static ShopOperationException Invalid(string message) => new(message, 400, "validation_error");
    private static ShopOperationException NotFound() => new("收款码不存在或不可用。", 404, "pos_qr_not_found");
    private sealed record Replay(string RequestHash, string ResultJson);
    internal sealed record QrImage(byte[] Image, string Mime);
}
