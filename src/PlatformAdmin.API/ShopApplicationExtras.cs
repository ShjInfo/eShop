using System.Security.Claims;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    public async Task<List<ApplicationCategoryOption>> GetApplicationCategoriesAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return (await connection.QueryAsync<ApplicationCategoryOption>(new CommandDefinition(
            "SELECT Id,Name FROM dbo.ShopCategory WHERE Deleted=false AND Published=true AND LTRIM(RTRIM(Name))<>'' ORDER BY DisplayOrder,Name,Id;", cancellationToken: ct))).AsList();
    }

    public async Task<bool> IsApplicationCategoryAsync(int id, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT CAST(COUNT(*) AS integer) FROM dbo.ShopCategory WHERE Id=@id AND Deleted=false AND Published=true;", new { id }, cancellationToken: ct)) > 0;
    }

    public async Task<bool> IsSelfHostedApplicationAsync(int shopId, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT CAST(COUNT(*) AS integer) FROM dbo.ShopApplication WHERE ShopId=@shopId AND HostingMode='self';", new { shopId }, cancellationToken: ct)) > 0;
    }

    public async Task<ShopAgreementDocument?> GetAgreementAsync(Guid? version, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return await connection.QueryFirstOrDefaultAsync<ShopAgreementDocument>(new CommandDefinition(
            "SELECT Id,FileName,Content FROM dbo.ShopAgreementDocument WHERE (@version IS NULL OR Id=@version) ORDER BY Revision DESC LIMIT 1;", new { version }, cancellationToken: ct));
    }

    public async Task<string> UploadAgreementAsync(UploadShopAgreementRequest request, CancellationToken ct)
    {
        if (request.Content is null || request.Content.Length is < 5 or > 4194304
            || !request.Content.AsSpan(0,5).SequenceEqual("%PDF-"u8))
            throw new ShopRegistrationException("请上传 PDF 协议文件（最大 4 MB）。", 400);
        var name = Path.GetFileName(request.FileName ?? "");
        if (name.Length is < 5 or > 200 || !name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)
            || name.Any(char.IsControl)) throw new ShopRegistrationException("PDF 文件名称无效（最多 200 字）。", 400);
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO dbo.ShopAgreementDocument(Id,FileName,Content) VALUES(@id,@name,@Content);", new { id, name, request.Content }, cancellationToken: ct));
        return id.ToString("D");
    }
}

public sealed class ShopAgreementDocument
{
    public Guid Id { get; set; }
    public string FileName { get; set; } = "";
    public byte[] Content { get; set; } = [];
}

public static class ShopApplicationExtras
{
    private const string TemplateVersion = "template-v1";
    public static void MapShopApplicationExtras(this WebApplication app)
    {
        app.MapGet("/api/shop-applications/options", async (PlatformAdminRepository repository, CancellationToken ct) =>
        {
            var agreement = await repository.GetAgreementAsync(null,ct);
            return Results.Ok(new ShopApplicationOptions(await repository.GetApplicationCategoriesAsync(ct),
                agreement?.Id.ToString("D") ?? TemplateVersion, agreement?.FileName ?? "平台开店协议模板（待正式发布）.txt"));
        }).RequireAuthorization("ShopApplicant");

        // Agreements contain public platform terms; browser viewing/downloading does not carry a bearer token.
        app.MapGet("/api/shop-agreement", async (string? version, bool? download, HttpContext context,
            PlatformAdminRepository repository, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            if (version == TemplateVersion)
                return Results.File(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory,"AgreementTemplate.txt"),ct),
                    "text/plain; charset=utf-8", download == true ? "shop-agreement-template.txt" : null);
            Guid? id = null;
            if (version is not null)
            {
                if (!Guid.TryParse(version,out var parsed)) return Results.BadRequest();
                id = parsed;
            }
            var agreement = await repository.GetAgreementAsync(id,ct);
            if (agreement is null && version is null)
                return Results.Redirect("/api/shop-agreement?version=" + TemplateVersion + (download == true ? "&download=true" : ""));
            return agreement is null ? Results.NotFound() : Results.File(agreement.Content,"application/pdf",download == true ? agreement.FileName : null);
        });

        app.MapPost("/api/platform/shop-agreement", async (UploadShopAgreementRequest request, HttpContext context,
            PlatformAdminRepository repository, CancellationToken ct) =>
        {
            var claim = context.User.FindFirst("global_person_id")?.Value;
            if (!Guid.TryParse(claim,out var person) || !await repository.IsPlatformAdminAsync(person,ct)) return Results.Forbid();
            try { return Results.Ok(await repository.UploadAgreementAsync(request,ct)); }
            catch (ShopRegistrationException e) { return Results.Problem(e.Message,statusCode:e.StatusCode); }
        }).RequireAuthorization("PlatformAdmin");
    }
}
