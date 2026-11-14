using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record ManagedShopCategory(int Id, string Name, string? Description, int? ParentCategoryId,
    bool Published, bool Deleted, int DisplayOrder, DateTime UpdatedOnUtc);
public sealed record UpdateShopCategory(string Name, string? Description, bool Published, int DisplayOrder, DateTime UpdatedOnUtc);

public sealed partial class PlatformAdminRepository
{
    public async Task<List<ManagedShopCategory>> GetManagedShopCategoriesAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return (await connection.QueryAsync<ManagedShopCategory>(new CommandDefinition("""
            SELECT Id,Name,Description,ParentCategoryId,Published,Deleted,DisplayOrder,UpdatedOnUtc
            FROM dbo.ShopCategory ORDER BY DisplayOrder,Name,Id
            """, cancellationToken: ct))).AsList();
    }

    public async Task<ManagedShopCategory> UpdateShopCategoryAsync(int id, UpdateShopCategory request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
            throw new ShopRegistrationException("分类名称不能为空且不能超过 200 字。", 400);
        if (request.Description?.Length > 4000)
            throw new ShopRegistrationException("分类说明不能超过 4000 字。", 400);
        if (request.DisplayOrder < 0)
            throw new ShopRegistrationException("排序必须为非负整数。", 400);

        await using var connection = new NpgsqlConnection(_connectionString);
        var result = await connection.QuerySingleOrDefaultAsync<ManagedShopCategory>(new CommandDefinition("""
            UPDATE dbo.ShopCategory SET Name=@Name,Description=@Description,Published=@Published,
                DisplayOrder=@DisplayOrder,UpdatedOnUtc=CURRENT_TIMESTAMP
            WHERE Id=@id AND UpdatedOnUtc=@UpdatedOnUtc
            RETURNING Id,Name,Description,ParentCategoryId,Published,Deleted,DisplayOrder,UpdatedOnUtc
            """, new { id, Name = request.Name.Trim(), Description = request.Description?.Trim(), request.Published,
                request.DisplayOrder, UpdatedOnUtc = request.UpdatedOnUtc.ToUniversalTime() }, cancellationToken: ct));
        if (result is not null) return result;
        var exists = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.ShopCategory WHERE Id=@id)", new { id }, cancellationToken: ct));
        throw new ShopRegistrationException(exists ? "分类已被其他管理员修改，请刷新后重新编辑。" : "分类不存在。", exists ? 409 : 404);
    }
}

public static class ShopCategoryManagementEndpoints
{
    public static void MapShopCategoryManagement(this WebApplication app)
    {
        var group = app.MapGroup("/api/platform/shop-categories").RequireAuthorization("PlatformAdmin");
        group.MapGet("/", async (HttpContext context, PlatformAdminRepository repository, CancellationToken ct) =>
        {
            if (!await Authorized(context, repository, ct)) return Results.Forbid();
            return Results.Ok(await repository.GetManagedShopCategoriesAsync(ct));
        });
        group.MapPut("/{id:int}", async (int id, UpdateShopCategory request, HttpContext context, PlatformAdminRepository repository, CancellationToken ct) =>
        {
            if (!await Authorized(context, repository, ct)) return Results.Forbid();
            try { return Results.Ok(await repository.UpdateShopCategoryAsync(id, request, ct)); }
            catch (ShopRegistrationException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        });
    }

    private static async Task<bool> Authorized(HttpContext context, PlatformAdminRepository repository, CancellationToken ct) =>
        Guid.TryParse(context.User.FindFirst("global_person_id")?.Value, out var person)
        && await repository.IsPlatformAdminAsync(person, ct);
}
