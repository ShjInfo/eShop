using Dapper;
using Npgsql;
namespace eShop.PlatformAdmin.API;

public sealed record ShopReviewOptions(List<ApplicationCategoryOption> Categories,List<ApplicationCategoryOption> Storages);
public sealed partial class PlatformAdminRepository
{
    public async Task<ShopReviewOptions> GetShopReviewOptionsAsync(CancellationToken ct)
    {
        await using var connection=new NpgsqlConnection(_connectionString);
        var categories=await GetApplicationCategoriesAsync(ct);
        var storages=(await connection.QueryAsync<ApplicationCategoryOption>(new CommandDefinition("SELECT Id,LTRIM(RTRIM(Name)) AS Name FROM dbo.ShopStorage WHERE LTRIM(RTRIM(Name))<>'' ORDER BY Name,Id",cancellationToken:ct))).AsList();
        return new(categories,storages);
    }
}
