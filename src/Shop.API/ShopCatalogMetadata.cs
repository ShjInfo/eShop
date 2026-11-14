using Dapper;
using Microsoft.AspNetCore.Authorization;
using eShop.ServiceDefaults;
using Npgsql;

namespace eShop.Shop.API;

public sealed partial class ShopCatalogRepository
{
    private static string MetadataSource(string kind)=>kind switch
    {
        "categories"=>"SELECT Id,trim(CatalogTypeName) AS Name FROM dbo.Product WHERE NOT Deleted",
        "brands"=>"SELECT Id,trim(CatalogBrandName) AS Name FROM dbo.Product WHERE NOT Deleted",
        "tags"=>"SELECT Id,trim(tag) AS Name FROM dbo.Product CROSS JOIN LATERAL unnest(Tags) tag WHERE NOT Deleted",
        _=>throw new ArgumentException("不支持的商品资料类型。")
    };
    private static async Task SyncMetadataAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,string kind,CancellationToken ct)
    {
        var source=MetadataSource(kind);
        await connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028905)",transaction:transaction,cancellationToken:ct));
        await connection.ExecuteAsync(new CommandDefinition($"""
            INSERT INTO dbo.CatalogMetadata(Kind,Name)
            SELECT @Kind,min(Name) FROM ({source}) source WHERE Name IS NOT NULL AND Name<>'' GROUP BY lower(Name)
            ON CONFLICT DO NOTHING;
            """,new{Kind=kind},transaction,cancellationToken:ct));
    }
    public async Task<ShopMetadataFacetPage> GetMetadataAsync(string kind,string? search,int pageIndex,int pageSize,CancellationToken ct)
    {
        if(pageIndex<0||pageSize<1||pageSize>100||pageIndex>int.MaxValue/pageSize||search?.Length>400)
            throw new ArgumentException("查询参数无效。");
        var source=MetadataSource(kind);
        var query=kind=="categories"?$"""
            WITH RECURSIVE source AS ({source}), tree AS (
                SELECT Id,Name,ParentId,Name::text Path,0 Depth FROM dbo.CatalogMetadata WHERE Kind='categories' AND ParentId IS NULL
                UNION ALL SELECT m.Id,m.Name,m.ParentId,t.Path||' / '||m.Name,t.Depth+1
                FROM dbo.CatalogMetadata m JOIN tree t ON m.ParentId=t.Id WHERE m.Kind='categories'
            ), grouped AS (
                SELECT t.Id,t.Name,t.ParentId,t.Path,t.Depth,count(DISTINCT s.Id) ProductCount FROM tree t
                LEFT JOIN source s ON lower(s.Name)=lower(t.Name)
                WHERE (@Search='' OR strpos(lower(t.Path),lower(@Search))>0) GROUP BY t.Id,t.Name,t.ParentId,t.Path,t.Depth
            )
            """:$"WITH source AS ({source}), grouped AS (SELECT m.Id,m.Name,m.ParentId,m.Name::text Path,0 Depth,count(DISTINCT s.Id) AS ProductCount FROM dbo.CatalogMetadata m LEFT JOIN source s ON lower(s.Name)=lower(m.Name) WHERE m.Kind=@Kind AND (@Search='' OR strpos(lower(m.Name),lower(@Search))>0) GROUP BY m.Id,m.Name,m.ParentId)";
        var args=new{Kind=kind,Search=search?.Trim()??"",Offset=pageIndex*pageSize,PageSize=pageSize};
        await using var connection=await OpenConnectionAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        await SyncMetadataAsync(connection,transaction,kind,ct);
        var count=await connection.ExecuteScalarAsync<long>(new CommandDefinition(query+" SELECT count(*) FROM grouped",args,transaction,cancellationToken:ct));
        var rows=(await connection.QueryAsync<ShopMetadataFacet>(new CommandDefinition(query+" SELECT Name,ProductCount,Id,ParentId,Path,Depth FROM grouped ORDER BY Path,Id LIMIT @PageSize OFFSET @Offset",args,transaction,cancellationToken:ct))).AsList();
        await transaction.CommitAsync(ct);
        return new(pageIndex,pageSize,count,rows);
    }
    public async Task<ShopMetadataFacet> SaveMetadataAsync(string kind,long? id,string name,CancellationToken ct,long? parentId=null)
    {
        _=MetadataSource(kind);
        if(string.IsNullOrWhiteSpace(name)||name.Trim().Length>400)throw new ArgumentException("名称不能为空且最多 400 字。");
        name=name.Trim();
        await using var connection=await OpenConnectionAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        await SyncMetadataAsync(connection,transaction,kind,ct);
        if(await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.CatalogMetadata WHERE Kind=@kind AND lower(Name)=lower(@name) AND (@id IS NULL OR Id<>@id))",new{kind,name,id},transaction,cancellationToken:ct)))
            throw new ArgumentException("已存在同名资料，请使用其他名称。");
        if(parentId is <0||kind!="categories"&&parentId is >0)throw new ArgumentException("父级分类无效。");
        long? targetParent=parentId is >0?parentId:null;
        if(kind=="categories"&&id.HasValue&&!parentId.HasValue)
            targetParent=await connection.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT ParentId FROM dbo.CatalogMetadata WHERE Id=@id AND Kind='categories'",new{id},transaction,cancellationToken:ct));
        if(targetParent.HasValue)
        {
            if(!await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.CatalogMetadata WHERE Id=@targetParent AND Kind='categories')",new{targetParent},transaction,cancellationToken:ct)))throw new ArgumentException("父级分类不存在或不属于本店。");
            if(id.HasValue&&await connection.ExecuteScalarAsync<bool>(new CommandDefinition("WITH RECURSIVE descendants AS (SELECT Id FROM dbo.CatalogMetadata WHERE Id=@id UNION ALL SELECT m.Id FROM dbo.CatalogMetadata m JOIN descendants d ON m.ParentId=d.Id) SELECT EXISTS(SELECT 1 FROM descendants WHERE Id=@targetParent)",new{id,targetParent},transaction,cancellationToken:ct)))throw new ArgumentException("不能将分类自身或其子分类设为父级。");
        }
        long savedId;
        if(id.HasValue)
        {
            var old=await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT Name FROM dbo.CatalogMetadata WHERE Id=@id AND Kind=@kind FOR UPDATE",new{id,kind},transaction,cancellationToken:ct))
                ??throw new KeyNotFoundException("资料不存在或已被删除，请刷新。");
            await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.CatalogMetadata SET Name=@name,ParentId=@targetParent WHERE Id=@id AND Kind=@kind",new{name,id,kind,targetParent},transaction,cancellationToken:ct));
            await UpdateMetadataProductsAsync(connection,transaction,kind,old,name,ct);savedId=id.Value;
        }
        else savedId=await connection.ExecuteScalarAsync<long>(new CommandDefinition("INSERT INTO dbo.CatalogMetadata(Kind,Name,ParentId) VALUES(@kind,@name,@targetParent) RETURNING Id",new{kind,name,targetParent},transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct);return new(name,0,savedId,targetParent);
    }
    public async Task<ShopCategoryCopyResult> CopyCategoryTreeAsync(ShopCategoryCopyRequest request,CancellationToken ct)
    {
        if(request.Nodes is null||request.Nodes.Length is <1 or >2000||request.Nodes.Any(x=>x is null||x.SourceId<=0||string.IsNullOrWhiteSpace(x.Name)||x.Name.Trim().Length>400)
            ||request.Nodes.Select(x=>x.SourceId).Distinct().Count()!=request.Nodes.Length||request.ParentId is <0||string.IsNullOrWhiteSpace(request.RootName)||request.RootName.Trim().Length>400)
            throw new ArgumentException("分类树数据无效，每次最多复制 2000 个分类，名称最多 400 字。");
        var source=request.Nodes.ToDictionary(x=>x.SourceId);
        if(!source.TryGetValue(request.RootSourceId,out var root)||root.ParentSourceId.HasValue)throw new ArgumentException("请选择有效的分类子树根节点。");
        var children=request.Nodes.Where(x=>x.SourceId!=root.SourceId).ToLookup(x=>x.ParentSourceId);
        var ordered=new List<ShopCategoryCopyNode>();var seen=new HashSet<int>();var pending=new Queue<ShopCategoryCopyNode>();pending.Enqueue(root);
        while(pending.Count>0)
        {
            var node=pending.Dequeue();if(!seen.Add(node.SourceId))throw new ArgumentException("分类树包含循环关系。");
            ordered.Add(node);foreach(var child in children[node.SourceId])pending.Enqueue(child);
        }
        if(ordered.Count!=request.Nodes.Length)throw new ArgumentException("分类子树包含缺失父级或循环关系。");
        await using var connection=await OpenConnectionAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        await SyncMetadataAsync(connection,transaction,"categories",ct);
        long? parentId=request.ParentId is >0?request.ParentId:null;
        if(parentId.HasValue&&!await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.CatalogMetadata WHERE Id=@parentId AND Kind='categories')",new{parentId},transaction,cancellationToken:ct)))
            throw new ArgumentException("目标父级分类不存在或不属于本店。");
        var names=(await connection.QueryAsync<string>(new CommandDefinition("SELECT Name FROM dbo.CatalogMetadata WHERE Kind='categories'",transaction:transaction,cancellationToken:ct))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copiedIds=new Dictionary<int,long>();var renamed=0;
        foreach(var node in ordered)
        {
            ct.ThrowIfCancellationRequested();var name=(node.SourceId==root.SourceId?request.RootName:node.Name).Trim();var original=name;var copy=0;
            while(names.Contains(name))
            {
                var suffix=++copy==1?"（副本）":$"（副本 {copy}）";
                name=original[..Math.Min(original.Length,400-suffix.Length)]+suffix;
            }
            if(copy>0)renamed++;names.Add(name);
            var targetParent=node.SourceId==root.SourceId?parentId:copiedIds[node.ParentSourceId!.Value];
            var id=await connection.ExecuteScalarAsync<long>(new CommandDefinition("INSERT INTO dbo.CatalogMetadata(Kind,Name,ParentId) VALUES('categories',@name,@targetParent) RETURNING Id",new{name,targetParent},transaction,cancellationToken:ct));
            copiedIds.Add(node.SourceId,id);
        }
        await transaction.CommitAsync(ct);return new(copiedIds[root.SourceId],ordered.Count,renamed);
    }
    public async Task<bool> DeleteMetadataAsync(string kind,long id,CancellationToken ct)
    {
        _=MetadataSource(kind);
        await using var connection=await OpenConnectionAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        await SyncMetadataAsync(connection,transaction,kind,ct);
        var name=await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT Name FROM dbo.CatalogMetadata WHERE Id=@id AND Kind=@kind FOR UPDATE",new{id,kind},transaction,cancellationToken:ct));
        if(name is null)return false;
        if(kind=="categories"&&await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.CatalogMetadata WHERE ParentId=@id)",new{id},transaction,cancellationToken:ct)))throw new ArgumentException("该分类下仍有子分类，请先移动或删除子分类。");
        await UpdateMetadataProductsAsync(connection,transaction,kind,name,null,ct);
        await connection.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.CatalogMetadata WHERE Id=@id AND Kind=@kind",new{id,kind},transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct);return true;
    }
    private static Task UpdateMetadataProductsAsync(NpgsqlConnection connection,NpgsqlTransaction transaction,string kind,string oldName,string? name,CancellationToken ct)
    {
        var sql=kind switch
        {
            "categories"=>"UPDATE dbo.Product SET CatalogTypeName=@name,CatalogTypeId=CASE WHEN @name IS NULL THEN 1 ELSE CatalogTypeId END,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE lower(trim(CatalogTypeName))=lower(@oldName)",
            "brands"=>"UPDATE dbo.Product SET CatalogBrandName=@name,CatalogBrandId=CASE WHEN @name IS NULL THEN 1 ELSE CatalogBrandId END,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE lower(trim(CatalogBrandName))=lower(@oldName)",
            _=>"UPDATE dbo.Product SET Tags=ARRAY(SELECT DISTINCT CASE WHEN lower(trim(tag))=lower(@oldName) THEN @name ELSE tag END FROM unnest(Tags) tag WHERE @name IS NOT NULL OR lower(trim(tag))<>lower(@oldName)),UpdatedOnUtc=CURRENT_TIMESTAMP WHERE EXISTS(SELECT 1 FROM unnest(Tags) tag WHERE lower(trim(tag))=lower(@oldName))"
        };
        return connection.ExecuteAsync(new CommandDefinition(sql,new{oldName,name},transaction,cancellationToken:ct));
    }
}

public static class ShopCatalogMetadataEndpoints
{
    public static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try{return await action();}
        catch(ArgumentException ex){return Results.Problem(ex.Message,statusCode:400);}
        catch(KeyNotFoundException ex){return Results.Problem(ex.Message,statusCode:404);}
    }
    public static void MapShopCatalogMetadata(this WebApplication app)
    {
        app.MapGet("/api/catalog/metadata/{kind}",async(string kind,HttpContext context,ShopCatalogRepository repository,
            IAuthorizationService authorization,CancellationToken ct,string? search=null,int pageIndex=0,int pageSize=50)=>
        {
            if(!(await authorization.AuthorizeAsync(context.User,await repository.GetOwnershipAsync(ct),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
            try{return Results.Ok(await repository.GetMetadataAsync(kind,search,pageIndex,pageSize,ct));}
            catch(ArgumentException ex){return Results.Problem(ex.Message,statusCode:400);}
        }).RequireAuthorization();
        app.MapPost("/api/catalog/metadata/categories/copy-tree",async(ShopCategoryCopyRequest request,HttpContext context,ShopCatalogRepository repository,IAuthorizationService authorization,CancellationToken ct)=>
        {
            if(!(await authorization.AuthorizeAsync(context.User,await repository.GetOwnershipAsync(ct),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
            return await ExecuteAsync(async()=>Results.Ok(await repository.CopyCategoryTreeAsync(request,ct)));
        }).RequireAuthorization();
        app.MapPost("/api/catalog/metadata/{kind}",async(string kind,ShopMetadataEdit request,HttpContext context,ShopCatalogRepository repository,IAuthorizationService authorization,CancellationToken ct)=>
        {
            if(!(await authorization.AuthorizeAsync(context.User,await repository.GetOwnershipAsync(ct),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
            return await ExecuteAsync(async()=>Results.Ok(await repository.SaveMetadataAsync(kind,null,request.Name,ct,request.ParentId)));
        }).RequireAuthorization();
        app.MapPut("/api/catalog/metadata/{kind}/{id:long}",async(string kind,long id,ShopMetadataEdit request,HttpContext context,ShopCatalogRepository repository,IAuthorizationService authorization,CancellationToken ct)=>
        {
            if(!(await authorization.AuthorizeAsync(context.User,await repository.GetOwnershipAsync(ct),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
            return await ExecuteAsync(async()=>Results.Ok(await repository.SaveMetadataAsync(kind,id,request.Name,ct,request.ParentId)));
        }).RequireAuthorization();
        app.MapDelete("/api/catalog/metadata/{kind}/{id:long}",async(string kind,long id,HttpContext context,ShopCatalogRepository repository,IAuthorizationService authorization,CancellationToken ct)=>
        {
            if(!(await authorization.AuthorizeAsync(context.User,await repository.GetOwnershipAsync(ct),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
            return await ExecuteAsync(async()=>await repository.DeleteMetadataAsync(kind,id,ct)?Results.Ok(true):Results.NotFound());
        }).RequireAuthorization();
    }
}
