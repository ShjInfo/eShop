using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed class ListingTemplateLibrary(IConfiguration configuration)
{
    private const string Draft = "Draft", Review = "Review", Published = "Published", Retired = "Retired";
    private const string Columns = "Code,Version,Definition::text AS Json,Status,Revision,array_to_json(ShopIds)::text AS ScopeJson,Digest";
    private static readonly Regex CodePattern = new("^[A-Z][A-Z0-9-]{1,23}$", RegexOptions.CultureInvariant);
    private static readonly Regex FieldPattern = new("^[a-z][a-z0-9_]{0,47}$", RegexOptions.CultureInvariant);

    internal static async Task InitializeAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var stream = typeof(ListingTemplateLibrary).Assembly
            .GetManifestResourceStream("PlatformAdmin.API.ListingLibrary.Schema.sql")!;
        using var reader = new StreamReader(stream);
        await db.ExecuteAsync(Command(await reader.ReadToEndAsync(ct), null, tx, ct));
        var existing = (await db.QueryAsync<string>(Command("SELECT Code FROM dbo.ListingLibraryCategory",null,tx,ct))).ToHashSet(StringComparer.Ordinal);
        var order = await db.ExecuteScalarAsync<int>(Command("SELECT coalesce(max(DisplayOrder),0) FROM dbo.ListingLibraryCategory",null,tx,ct));
        var templates = existing.Count==0 ? ListingTemplateCatalog.Templates :
            ListingTemplateCatalog.Templates.Where(t=>t.Code is "S28" or "S29" or "S30" or "S31" or "S32");
        foreach (var template in templates.Where(t=>!existing.Contains(t.Code)))
        {
            await db.ExecuteAsync(Command("""
                INSERT INTO dbo.ListingLibraryCategory(Code,Family,DisplayOrder) VALUES(@Code,@Code,@order)
                """, new { template.Code, order = ++order }, tx, ct));
            await InsertAsync(db, tx, template, Published, ct);
            var ordinal = 0;
            foreach (var sample in ListingGallerySampleCatalog.Describe(template.Code))
            {
                var asset = await ListingGallerySampleCatalog.ReadAsync(template.Code, sample.ImageKey, ct)
                    ?? throw new InvalidOperationException("Listing library seed image is missing.");
                await InsertImageAsync(db, tx, sample.ImageKey, sample.Name, asset.MimeType, asset.Content, sample.PreviewUrl, ct);
                await LinkImageAsync(db, tx, template.Code, template.Version, sample.ImageKey, ordinal++, ct);
            }
            await RefreshDigestAsync(db, tx, template.Code, template.Version, ct);
        }
        if(existing.Count==0)
            foreach (var template in ListingTemplateCatalog.HistoricalTemplates)
                await InsertAsync(db, tx, template, Retired, ct);
    }

    public async Task<ListingEditTemplate[]> ActiveAsync(int shopId, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        var definitions = await db.QueryAsync<string>(Command("""
            SELECT v.Definition::text
            FROM dbo.ListingLibraryCategory c
            CROSS JOIN LATERAL (
                SELECT Definition FROM dbo.ListingLibraryVersion
                WHERE Code=c.Code AND Status='Published' AND (cardinality(ShopIds)=0 OR @shopId=ANY(ShopIds))
                ORDER BY Version DESC LIMIT 1
            ) v ORDER BY c.DisplayOrder,c.Code
            """, new { shopId }, null, ct));
        return definitions.Select(Decode).ToArray();
    }

    public async Task<ListingEditTemplate?> FindActiveAsync(string code, int shopId, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        var json = await db.QuerySingleOrDefaultAsync<string>(Command("""
            SELECT Definition::text FROM dbo.ListingLibraryVersion
            WHERE Code=@code AND Status='Published' AND (cardinality(ShopIds)=0 OR @shopId=ANY(ShopIds))
            ORDER BY Version DESC LIMIT 1
            """, new { code, shopId }, null, ct));
        return json is null ? null : Decode(json);
    }

    public async Task<ListingEditTemplate> ReadPinnedAsync(string code, int version, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        var row = await ReadAsync(db, null, code, version, ct);
        if (row is null || row.Status is not (Published or Retired)) throw Missing();
        return Decode(row.Json);
    }

    public async Task<ListingLibraryVersion[]> VersionsAsync(CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        var rows = (await db.QueryAsync<VersionRow>(Command(
            $"SELECT {Columns} FROM dbo.ListingLibraryVersion ORDER BY Code,Version DESC", null, null, ct))).ToArray();
        var samples = (await db.QueryAsync<SampleRow>(Command("""
            SELECT v.Code,v.Version,i.ImageKey,i.Name,i.LegacyUrl FROM dbo.ListingLibraryVersionImage v
            JOIN dbo.ListingLibraryImage i ON i.ImageKey=v.ImageKey ORDER BY v.Ordinal
            """, null, null, ct))).ToLookup(item => (item.Code, item.Version));
        return rows.Select(row => View(row, samples[(row.Code, row.Version)])).ToArray();
    }

    public async Task<ListingLibraryVersion> VersionAsync(string code, int version, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await ViewAsync(db, null, code, version, ct);
    }

    public async Task<ListingGallerySample[]> SamplesAsync(ListingEditTemplate template, string previewRoot, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        var rows = await ReadSamplesAsync(db, null, template.Code, template.Version, ct);
        return rows.Select(s => new ListingGallerySample(s.ImageKey, s.Name, s.LegacyUrl ?? $"{previewRoot}/{s.ImageKey:D}")).ToArray();
    }

    public async Task<ShopListingGalleryRepository.GalleryAsset?> ImageAsync(string code, int version, Guid key, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<ShopListingGalleryRepository.GalleryAsset>(Command("""
            SELECT i.MimeType,i.Content FROM dbo.ListingLibraryVersionImage v
            JOIN dbo.ListingLibraryImage i ON i.ImageKey=v.ImageKey
            WHERE v.Code=@code AND v.Version=@version AND v.ImageKey=@key
            """, new { code, version, key }, null, ct));
    }

    public async Task<bool> IsSampleAsync(Guid key, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.ExecuteScalarAsync<bool>(Command(
            "SELECT EXISTS(SELECT 1 FROM dbo.ListingLibraryImage WHERE ImageKey=@key)", new { key }, null, ct));
    }

    public Task<ListingLibraryVersion> CopyAsync(ListingLibraryCopy input, Guid actor, CancellationToken ct) =>
        WriteAsync(async (db, tx) =>
        {
            var source = await ReadAsync(db, tx, input.SourceCode, input.SourceVersion, ct) ?? throw Missing();
            if (source.Status == Retired) throw Conflict("历史版本供查阅。请从当前模板版本复制。");
            var original = Decode(source.Json);
            var code = string.IsNullOrWhiteSpace(input.NewCode) ? source.Code : input.NewCode.Trim().ToUpperInvariant();
            if (!CodePattern.IsMatch(code)) throw Invalid("类目编号请使用 2–24 位字母、数字或连字符，并以字母开头。");
            if (code != source.Code)
            {
                var inserted = await db.ExecuteAsync(Command("""
                    INSERT INTO dbo.ListingLibraryCategory(Code,Family,DisplayOrder)
                    SELECT @code,Family,(SELECT coalesce(max(DisplayOrder),0)+1 FROM dbo.ListingLibraryCategory)
                    FROM dbo.ListingLibraryCategory WHERE Code=@sourceCode
                    ON CONFLICT DO NOTHING
                    """, new { code, sourceCode=source.Code }, tx, ct));
                if (inserted != 1) throw Conflict("该类目编号已有记录。请在原类目下复制新版本。");
            }
            var version = await db.ExecuteScalarAsync<int>(Command(
                "SELECT coalesce(max(Version),0)+1 FROM dbo.ListingLibraryVersion WHERE Code=@code", new { code }, tx, ct));
            var copied = original with { Code = code, Version = version, DraftOnly = original.DraftOnly || code != source.Code };
            await InsertAsync(db, tx, copied, Draft, ct);
            await db.ExecuteAsync(Command("""
                INSERT INTO dbo.ListingLibraryVersionImage(Code,Version,ImageKey,Ordinal)
                SELECT @code,@version,ImageKey,Ordinal FROM dbo.ListingLibraryVersionImage
                WHERE Code=@SourceCode AND Version=@SourceVersion
                """, new { code, version, SourceCode = source.Code, SourceVersion = source.Version }, tx, ct));
            return await FinishAsync(db, tx, code, version, actor, "Copy", $"{source.Code}/v{source.Version}", ct);
        }, ct);

    public Task<ListingLibraryVersion> EditAsync(string code, int version, ListingLibraryEdit input, Guid actor, CancellationToken ct) =>
        WriteAsync(async (db, tx) =>
        {
            var row = await RequireAsync(db, tx, code, version, input.Revision, Draft, ct);
            var original = Decode(row.Json);
            var name = Clean(input.Name, 120, "模板名称");
            var example = Clean(input.Example, 120, "商品示例");
            var fields = ValidateFields(original, input.Fields);
            var added = fields.Select(f => f.Key).Except(original.Fields.Select(f => f.Key), StringComparer.Ordinal);
            var agreement = original.Agreement is { } existing ? existing with { ScopeFields = [..existing.ScopeFields, ..added] } : null;
            var template = original with { Name = name, Example = example, Fields = fields, Agreement = agreement };
            await db.ExecuteAsync(Command("""
                UPDATE dbo.ListingLibraryVersion SET Definition=CAST(@json AS jsonb)
                WHERE Code=@code AND Version=@version
                """, new { json = Encode(template), code, version }, tx, ct));
            return await FinishAsync(db, tx, code, version, actor, "Edit", null, ct);
        }, ct);

    public Task<ListingLibraryVersion> ChangeAsync(string code, int version, ListingLibraryChange input, Guid actor, CancellationToken ct) =>
        WriteAsync(async (db, tx) =>
        {
            var (from, to) = input.Action switch
            {
                "submit" => (Draft, Review), "return" => (Review, Draft),
                "publish" => (Review, Published), "retire" => (Published, Retired),
                _ => throw Invalid("请选择有效的模板操作。")
            };
            var reason = Clean(input.Reason, 500, "送审、审核或停用说明");
            var row = await RequireAsync(db, tx, code, version, input.Revision, from, ct);
            var shopIds = to == Published ? (input.ShopIds ?? []).Distinct().Order().ToArray() : row.ShopIds;
            if (shopIds.Length > 500 || shopIds.Any(id => id <= 0)) throw Invalid("请核对开放店铺编号。");
            if (to == Published && shopIds.Length > 0)
            {
                var count = await db.ExecuteScalarAsync<int>(Command(
                    "SELECT count(*)::int FROM dbo.Shop WHERE Id=ANY(@shopIds)", new { shopIds }, tx, ct));
                if (count != shopIds.Length) throw Invalid("开放范围包含不存在的店铺。");
            }
            await db.ExecuteAsync(Command("""
                UPDATE dbo.ListingLibraryVersion SET Status=@to,ShopIds=@shopIds WHERE Code=@code AND Version=@version
                """, new { code, version, to, shopIds }, tx, ct));
            return await FinishAsync(db, tx, code, version, actor, input.Action, reason, ct);
        }, ct);

    public Task<ListingLibraryVersion> AddImageAsync(string code, int version, long revision, string name, byte[] bytes, Guid actor, CancellationToken ct) =>
        WriteAsync(async (db, tx) =>
        {
            await RequireAsync(db, tx, code, version, revision, Draft, ct);
            name = Clean(name, 120, "图片名称");
            var mime = ShopCatalogRepository.DetectExtension(bytes) switch
            {
                "jpg" => "image/jpeg", "png" => "image/png", "webp" => "image/webp",
                _ => throw Invalid("请选择 JPG、PNG 或 WebP 示例图。")
            };
            var samples = await ReadSamplesAsync(db, tx, code, version, ct);
            if (samples.Length >= ListingGallery.ImageLimit) throw Invalid("此模板的示例图数量已达上限。");
            var id = Guid.NewGuid();
            await InsertImageAsync(db, tx, id, name, mime, bytes, null, ct);
            var ordinal = await db.ExecuteScalarAsync<int>(Command("""
                SELECT coalesce(max(Ordinal),-1)+1 FROM dbo.ListingLibraryVersionImage WHERE Code=@code AND Version=@version
                """, new { code, version }, tx, ct));
            await LinkImageAsync(db, tx, code, version, id, ordinal, ct);
            return await FinishAsync(db, tx, code, version, actor, "AddImage", id.ToString("D"), ct);
        }, ct);

    public Task<ListingLibraryVersion> RemoveImageAsync(string code, int version, long revision, Guid key, Guid actor, CancellationToken ct) =>
        WriteAsync(async (db, tx) =>
        {
            await RequireAsync(db, tx, code, version, revision, Draft, ct);
            if (await db.ExecuteAsync(Command("""
                DELETE FROM dbo.ListingLibraryVersionImage WHERE Code=@code AND Version=@version AND ImageKey=@key
                """, new { code, version, key }, tx, ct)) != 1) throw Missing();
            return await FinishAsync(db, tx, code, version, actor, "RemoveImage", key.ToString("D"), ct);
        }, ct);

    public Task<ListingLibraryVersion> SetCoverAsync(string code, int version, long revision, Guid key, Guid actor, CancellationToken ct) =>
        WriteAsync(async (db, tx) =>
        {
            await RequireAsync(db, tx, code, version, revision, Draft, ct);
            var samples = await ReadSamplesAsync(db, tx, code, version, ct);
            if (!samples.Any(sample => sample.ImageKey == key)) throw Missing();
            if (samples[0].ImageKey == key) return await ViewAsync(db, tx, code, version, ct);
            var order = samples.Select(sample => sample.ImageKey).Where(id => id != key).Prepend(key).ToArray();
            await db.ExecuteAsync(Command("DELETE FROM dbo.ListingLibraryVersionImage WHERE Code=@code AND Version=@version",
                new { code, version }, tx, ct));
            await db.ExecuteAsync(Command("""
                INSERT INTO dbo.ListingLibraryVersionImage(Code,Version,ImageKey,Ordinal)
                SELECT @code,@version,k,(position-1)::int
                FROM unnest(@order::uuid[]) WITH ORDINALITY AS sorted(k,position)
                """, new { code, version, order }, tx, ct));
            return await FinishAsync(db, tx, code, version, actor, "SetCover", key.ToString("D"), ct);
        }, ct);

    private async Task<T> WriteAsync<T>(Func<NpgsqlConnection,NpgsqlTransaction,Task<T>> write, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(Command("SELECT pg_advisory_xact_lock(751028977)", null, tx, ct));
        var result = await write(db, tx);
        await tx.CommitAsync(ct);
        return result;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var db = new NpgsqlConnection(configuration.GetConnectionString("platformdb"));
        try { await db.OpenAsync(ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }

    private static ListingEditField[] ValidateFields(ListingEditTemplate original, ListingEditField[]? fields)
    {
        if (fields is null || fields.Length is < 1 or > 60 || fields.Any(f => f is null || f.Key is null || !FieldPattern.IsMatch(f.Key))
            || fields.Select(f => f.Key).Distinct(StringComparer.Ordinal).Count() != fields.Length)
            throw Invalid("请核对字段编号及数量，字段编号不得重复。");
        var baseline = original.Fields.ToDictionary(f => f.Key, StringComparer.Ordinal);
        var result = fields.Select(field => field with { Label = Clean(field.Label, 120, "字段名称") }).ToArray();
        foreach (var field in result)
        {
            if (baseline.TryGetValue(field.Key, out var prior))
            {
                if (prior.Kind != field.Kind || prior.Required != field.Required || prior.Minimum != field.Minimum ||
                    !(prior.Options ?? []).SequenceEqual(field.Options ?? [], StringComparer.Ordinal))
                    throw Invalid("已有字段的类型、必填状态、计量和可选值由对应业务能力维护。");
            }
            else if (field.Kind != "text" || field.Required || field.Minimum != 0 || field.Options is not null ||
                field.Key.StartsWith(ListingAgreementLayout.EvidencePrefix, StringComparison.Ordinal))
                throw Invalid("可添加选填文本字段。计价、必填和验收字段由对应业务能力维护。");
        }
        if (baseline.Keys.Except(result.Select(f => f.Key), StringComparer.Ordinal).Any())
            throw Invalid("请保留原模板字段。");
        var edited = result.ToDictionary(field => field.Key, StringComparer.Ordinal);
        return [..original.Fields.Select(field => edited[field.Key]), ..result.Where(field => !baseline.ContainsKey(field.Key))];
    }

    private static async Task<ListingLibraryVersion> FinishAsync(NpgsqlConnection db, NpgsqlTransaction tx, string code,
        int version, Guid actor, string action, string? reason, CancellationToken ct)
    {
        await RefreshDigestAsync(db, tx, code, version, ct);
        var view = await ViewAsync(db, tx, code, version, ct);
        await db.ExecuteAsync(Command("""
            WITH changed AS (
                UPDATE dbo.ListingLibraryVersion SET Revision=Revision+1 WHERE Code=@code AND Version=@version
                RETURNING Code,Version,Revision,Digest
            ) INSERT INTO dbo.ListingLibraryAudit(Code,Version,Revision,Actor,Action,Reason,Digest)
            SELECT Code,Version,Revision,@actor,@action,@reason,Digest FROM changed
            """, new { code, version, actor, action, reason }, tx, ct));
        return view with { Revision = view.Revision + 1 };
    }

    private static async Task<VersionRow> RequireAsync(NpgsqlConnection db, NpgsqlTransaction tx, string code, int version,
        long revision, string status, CancellationToken ct)
    {
        var row = await ReadAsync(db, tx, code, version, ct) ?? throw Missing();
        if (row.Status != status || row.Revision != revision) throw Conflict("模板状态或版本已变化，请重新打开。");
        return row;
    }

    private static Task<VersionRow?> ReadAsync(NpgsqlConnection db, NpgsqlTransaction? tx, string code, int version, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<VersionRow>(Command(
            $"SELECT {Columns} FROM dbo.ListingLibraryVersion WHERE Code=@code AND Version=@version", new { code, version }, tx, ct));

    private static async Task<SampleRow[]> ReadSamplesAsync(NpgsqlConnection db, NpgsqlTransaction? tx, string code, int version, CancellationToken ct) =>
        (await db.QueryAsync<SampleRow>(Command("""
            SELECT v.Code,v.Version,i.ImageKey,i.Name,i.LegacyUrl FROM dbo.ListingLibraryVersionImage v
            JOIN dbo.ListingLibraryImage i ON i.ImageKey=v.ImageKey
            WHERE v.Code=@code AND v.Version=@version ORDER BY v.Ordinal
            """, new { code, version }, tx, ct))).ToArray();

    private static async Task<ListingLibraryVersion> ViewAsync(NpgsqlConnection db, NpgsqlTransaction? tx, string code, int version, CancellationToken ct) =>
        View(await ReadAsync(db, tx, code, version, ct) ?? throw Missing(), await ReadSamplesAsync(db, tx, code, version, ct));

    private static ListingLibraryVersion View(VersionRow row, IEnumerable<SampleRow> samples) =>
        new(Decode(row.Json), row.Status, row.Revision, row.ShopIds, row.Digest,
            samples.Select(image => new ListingLibraryMedia(image.ImageKey, image.Name)).ToArray());

    private static Task InsertAsync(NpgsqlConnection db, NpgsqlTransaction tx, ListingEditTemplate template, string status, CancellationToken ct) =>
        db.ExecuteAsync(Command("""
            INSERT INTO dbo.ListingLibraryVersion(Code,Version,Definition,Status,Digest)
            VALUES(@Code,@Version,CAST(@json AS jsonb),@status,@digest)
            """, new { template.Code, template.Version, json = Encode(template), status, digest = Digest(Encode(template)) }, tx, ct));

    private static Task InsertImageAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid key, string name, string mime, byte[] bytes, string? legacy, CancellationToken ct) =>
        db.ExecuteAsync(Command("""
            INSERT INTO dbo.ListingLibraryImage(ImageKey,Name,MimeType,Content,Digest,LegacyUrl)
            VALUES(@key,@name,@mime,@bytes,@digest,@legacy)
            """, new { key, name, mime, bytes, digest = Convert.ToHexString(SHA256.HashData(bytes)), legacy }, tx, ct));

    private static Task LinkImageAsync(NpgsqlConnection db, NpgsqlTransaction tx, string code, int version, Guid key, int ordinal, CancellationToken ct) =>
        db.ExecuteAsync(Command("""
            INSERT INTO dbo.ListingLibraryVersionImage(Code,Version,ImageKey,Ordinal) VALUES(@code,@version,@key,@ordinal)
            """, new { code, version, key, ordinal }, tx, ct));

    private static async Task RefreshDigestAsync(NpgsqlConnection db, NpgsqlTransaction tx, string code, int version, CancellationToken ct)
    {
        var payload = await db.ExecuteScalarAsync<string>(Command("""
            SELECT Definition::text || coalesce((
                SELECT string_agg(concat_ws(':',i.ImageKey,i.Digest,i.Name), E'\n' ORDER BY a.Ordinal)
                FROM dbo.ListingLibraryVersionImage a JOIN dbo.ListingLibraryImage i ON i.ImageKey=a.ImageKey
                WHERE a.Code=v.Code AND a.Version=v.Version
            ),'') FROM dbo.ListingLibraryVersion v WHERE Code=@code AND Version=@version
            """, new { code, version }, tx, ct));
        await db.ExecuteAsync(Command("""
            UPDATE dbo.ListingLibraryVersion SET Digest=@digest WHERE Code=@code AND Version=@version
            """, new { code, version, digest = Digest(payload!) }, tx, ct));
    }

    private static string Encode(ListingEditTemplate template) => JsonSerializer.Serialize(template);
    private static ListingEditTemplate Decode(string json) => JsonSerializer.Deserialize<ListingEditTemplate>(json)!;
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Clean(string? value, int maximum, string label)
    {
        value = value?.Trim();
        if (value is null || value.Length == 0 || value.Length > maximum || value.Any(char.IsControl))
            throw Invalid($"{label}不能为空且最多 {maximum} 字。");
        return value;
    }
    private static CommandDefinition Command(string sql, object? args, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);
    private static ShopRegistrationException Invalid(string text) => new(text, 400);
    private static ShopRegistrationException Conflict(string text) => new(text, 409);
    private static ShopRegistrationException Missing() => new("找不到该类目模板或版本。", 404);
    private sealed record VersionRow(string Code, int Version, string Json, string Status, long Revision, string ScopeJson, string Digest)
    {
        public int[] ShopIds => JsonSerializer.Deserialize<int[]>(ScopeJson)!;
    }
    private sealed record SampleRow(string Code, int Version, Guid ImageKey, string Name, string? LegacyUrl);
}
