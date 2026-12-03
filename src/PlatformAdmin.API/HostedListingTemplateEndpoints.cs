using System.Security.Claims;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class HostedListingTemplateEndpoints
{
    public static void MapHostedListingTemplates(this RouteGroupBuilder routes)
    {
        var group=routes.MapGroup("/api/listing-templates").WithMetadata(new HostedManagementOperation());
        group.MapGet("",()=>Results.Ok(ListingTemplateCatalog.Templates));
        group.MapListingGalleryRoutes();
        group.MapListingServiceAgreementRoutes();
        group.MapGet("/drafts",async(HttpContext context,int? page,CancellationToken ct)=>
            Results.Ok(await Repository(context).ListAsync(page??1,ct)));
        group.MapGet("/drafts/{key:guid}",async(HttpContext context,Guid key,CancellationToken ct)=>
            await Repository(context).ReadAsync(key,ct) is {} draft?Results.Ok(draft):Results.NotFound());
        group.MapPut("/drafts/{key:guid}",async(HttpContext context,Guid key,SaveListingEditDraft input,CancellationToken ct)=>
            Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var actor)&&actor!=Guid.Empty
                ?Results.Ok(await Repository(context).SaveAsync(key,actor,input,ct)):Results.Forbid());
    }

    private static ShopListingDraftRepository Repository(HttpContext context)=>
        new(((ShopCatalogRepository)context.Items[typeof(ShopCatalogRepository)]!).ConnectionString);
}

internal sealed class ShopListingDraftRepository(string connectionString)
{
    private const int PageSize=30;
    private const string Summary="DraftKey,TemplateCode,Title,Revision,UpdatedAt";
    private const string Details="DraftKey,TemplateCode,TemplateVersion,Title,FieldValues::text AS ValuesJson,Revision,UpdatedAt";

    public async Task<ListingEditDraftPage> ListAsync(int page,CancellationToken ct)
    {
        if(page is <1 or >100000)throw new ShopRegistrationException("草稿页码无效。",400);
        await using var db=await OpenAsync(ct);
        var rows=(await db.QueryAsync<ListingEditDraftSummary>(new CommandDefinition($"""
            SELECT {Summary} FROM dbo.ShopListingDraft ORDER BY UpdatedAt DESC,DraftKey
            OFFSET @offset LIMIT @limit
            """,new{offset=(page-1)*PageSize,limit=PageSize+1},cancellationToken:ct))).ToArray();
        return new(rows.Take(PageSize).ToArray(),page,rows.Length>PageSize);
    }

    public async Task<ListingEditDraft?> ReadAsync(Guid key,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var row=await db.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition($"""
            SELECT {Details} FROM dbo.ShopListingDraft WHERE DraftKey=@key
            """,new{key},cancellationToken:ct));
        return row is null?null:View(row);
    }

    public async Task<ListingEditDraft> SaveAsync(Guid key,Guid actor,SaveListingEditDraft input,CancellationToken ct)
    {
        var template=ListingTemplateCatalog.Get(input.TemplateCode);
        if(input.TemplateVersion!=template.Version)throw Conflict("模板已更新，请重新打开后核对字段。");
        var title=input.Title?.Trim()??"";
        if(key==Guid.Empty||input.Revision is <0 or long.MaxValue||title.Length is 0 or >120||title.Any(char.IsControl))
            throw new ShopRegistrationException("请填写有效的草稿编号和上架名称。",400);
        var values=ListingTemplateCatalog.Normalize(template,input.Fields);
        var json=JsonSerializer.Serialize(values);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        var args=new{key,template.Code,template.Version,title,json,input.Revision};
        var saved=input.Revision==0
            ?await db.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition($"""
                INSERT INTO dbo.ShopListingDraft(DraftKey,TemplateCode,TemplateVersion,Title,FieldValues)
                VALUES(@key,@Code,@Version,@title,CAST(@json AS jsonb))
                ON CONFLICT DO NOTHING RETURNING {Details}
                """,args,tx,cancellationToken:ct))
            :await db.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition($"""
                UPDATE dbo.ShopListingDraft SET Title=@title,FieldValues=CAST(@json AS jsonb),
                    Revision=Revision+1,UpdatedAt=clock_timestamp()
                WHERE DraftKey=@key AND Revision=@Revision AND TemplateCode=@Code AND TemplateVersion=@Version
                AND (Title<>@title OR FieldValues<>CAST(@json AS jsonb)) RETURNING {Details}
                """,args,tx,cancellationToken:ct));
        if(saved is not null)
        {
            if(input.Revision==0)
            {
                await ShopListingGalleryRepository.CopyTemplateAsync(db,tx,template.Code,key,ct);
                await ShopListingServiceAgreementRepository.CopyTemplateAsync(db,tx,template,key,ct);
            }
            await ShopAuditWriter.WriteAsync(db,tx,"ShopListingDraft",key,input.Revision==0?"Create":"Update",actor,null,
                new{template.Code,template.Version,saved.Revision},ct);
        }
        else
            saved=await db.QuerySingleOrDefaultAsync<DraftRow>(new CommandDefinition($"""
                SELECT {Details} FROM dbo.ShopListingDraft
                WHERE DraftKey=@key AND TemplateCode=@Code AND TemplateVersion=@Version
                    AND Revision IN (@Revision,@Revision+1) AND Title=@title AND FieldValues=CAST(@json AS jsonb)
                """,args,tx,cancellationToken:ct))
                ??throw Conflict("草稿已被更新或模板与原草稿不一致。请打开本店最新草稿。");
        await tx.CommitAsync(ct);
        return View(saved);
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var db=new NpgsqlConnection(connectionString);
        try{await db.OpenAsync(ct);return db;}
        catch{await db.DisposeAsync();throw;}
    }

    private static ListingEditDraft View(DraftRow row)
    {
        var template=ListingTemplateCatalog.Get(row.TemplateCode);
        var fields=JsonSerializer.Deserialize<Dictionary<string,string>>(row.ValuesJson)!;
        return new(row.DraftKey,row.TemplateCode,row.TemplateVersion,row.Title,fields,row.Revision,row.UpdatedAt,
            ListingTemplateCatalog.Missing(template,fields));
    }

    private static ShopRegistrationException Conflict(string message)=>new(message,409);
    private sealed record DraftRow(Guid DraftKey,string TemplateCode,int TemplateVersion,string Title,string ValuesJson,long Revision,DateTime UpdatedAt);
}
