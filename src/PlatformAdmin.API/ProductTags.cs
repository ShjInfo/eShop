using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record ProductTagRow(int Id,string Name);
public sealed record ProductTagPage(List<ProductTagRow> Items,int TotalCount,int Page,int PageSize);

public sealed partial class PlatformAdminRepository
{
    public async Task<ProductTagPage> GetProductTagsAsync(string? search,int page,int pageSize,CancellationToken ct)
    {
        if(page<1||pageSize<1||pageSize>100||page>int.MaxValue/pageSize||search?.Length>400)
            throw new ShopRegistrationException("查询参数无效：每页最多 100 条，搜索文字最多 400 字。",400);
        var args=new{Search=search?.Trim()??"",Offset=(page-1)*pageSize,PageSize=pageSize};
        const string filter="(@Search='' OR strpos(lower(Name),lower(@Search))>0 OR strpos(CAST(Id AS text),@Search)>0)";
        await using var connection=new NpgsqlConnection(_connectionString);
        var count=await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            $"SELECT CAST(count(*) AS integer) FROM dbo.ProductTag WHERE {filter}",args,cancellationToken:ct));
        var rows=(await connection.QueryAsync<ProductTagRow>(new CommandDefinition(
            $"SELECT Id,Name FROM dbo.ProductTag WHERE {filter} ORDER BY Name,Id LIMIT @PageSize OFFSET @Offset",args,cancellationToken:ct))).AsList();
        return new(rows,count,page,pageSize);
    }
}

public static class ProductTagEndpoints
{
    public static void MapProductTags(this WebApplication app)
    {
        app.MapGet("/api/platform/product-tags",async(HttpContext context,PlatformAdminRepository repository,CancellationToken ct,
            string? search=null,int page=1,int pageSize=50)=>
        {
            context.Response.Headers.CacheControl="no-store";
            if(!Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var person)||!await repository.IsPlatformAdminAsync(person,ct))
                return Results.Forbid();
            try{return Results.Ok(await repository.GetProductTagsAsync(search,page,pageSize,ct));}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        }).RequireAuthorization("PlatformAdmin");
    }
}
