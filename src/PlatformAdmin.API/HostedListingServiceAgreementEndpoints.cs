using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class HostedListingServiceAgreementEndpoints
{
    public static void MapListingServiceAgreementRoutes(this RouteGroupBuilder templates)
    {
        var routes=templates.MapGroup("/service-agreements/{kind}/{id}");
        routes.MapGet("",async(string kind,string id,HttpContext context,CancellationToken ct)=>
            Results.Ok(await Repo(context).ReadAsync(kind,id,ct)));
        routes.MapPut("",async(string kind,string id,SaveListingServiceAgreement input,HttpContext context,CancellationToken ct)=>
            Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var actor)&&actor!=Guid.Empty
                ?Results.Ok(await Repo(context).SaveAsync(kind,id,input,actor,ct)):Results.Forbid());
    }

    private static ShopListingServiceAgreementRepository Repo(HttpContext context)=>
        new(((ShopCatalogRepository)context.Items[typeof(ShopCatalogRepository)]!).ConnectionString);
}

internal sealed class ShopListingServiceAgreementRepository(string connectionString)
{
    public async Task<ListingServiceAgreement> ReadAsync(string kind,string id,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        var target=await ResolveAsync(db,null,kind,id,ct);
        return await StoredAsync(db,null,target.Scope,ct)??Default(target.Template);
    }

    public async Task<ListingServiceAgreement> SaveAsync(string kind,string id,SaveListingServiceAgreement input,Guid actor,CancellationToken ct)
    {
        var title=input.Title?.Trim()??"";
        var body=input.Body?.Replace("\r\n","\n").Trim()??"";
        if(input.Revision is <0 or long.MaxValue||title.Length is 0 or >120||title.Any(char.IsControl)
            ||body.Length is 0 or >6000||body.Any(c=>char.IsControl(c)&&c is not ('\n' or '\t')))
            throw new ShopRegistrationException("请填写协议标题和正文，正文最多 6000 字。",400);
        await using var db=new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        await LockAsync(db,tx,ct);
        var target=await ResolveAsync(db,tx,kind,id,ct);
        var current=await StoredAsync(db,tx,target.Scope,ct)??Default(target.Template);
        if(current.Title==title&&current.Body==body)
        {
            await tx.CommitAsync(ct);
            return current;
        }
        if(current.Revision!=input.Revision)
            throw new ShopRegistrationException("服务协议已变化，请重新打开后核对。",409);
        var result=await db.QuerySingleAsync<ListingServiceAgreement>(new CommandDefinition("""
            INSERT INTO dbo.ShopListingServiceAgreement(ScopeKey,Title,Body,Revision) VALUES(@Scope,@title,@body,1)
            ON CONFLICT(ScopeKey) DO UPDATE SET Title=EXCLUDED.Title,Body=EXCLUDED.Body,
                Revision=ShopListingServiceAgreement.Revision+1
            RETURNING Title,Body,Revision
            """,new{target.Scope,title,body},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"ShopListingServiceAgreement",Guid.NewGuid(),"SaveAgreement",actor,null,
            new{target.Scope,result.Revision},ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public static async Task CopyTemplateAsync(NpgsqlConnection db,NpgsqlTransaction tx,ListingEditTemplate template,Guid draft,CancellationToken ct)
    {
        if(!IsService(template))return;
        await LockAsync(db,tx,ct);
        var agreement=await StoredAsync(db,tx,"template:"+template.Code,ct)??Default(template);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopListingServiceAgreement(ScopeKey,Title,Body,Revision)
            VALUES(@scope,@Title,@Body,1)
            """,new{scope="draft:"+draft.ToString("D"),agreement.Title,agreement.Body},tx,cancellationToken:ct));
    }

    private static async Task<(string Scope,ListingEditTemplate Template)> ResolveAsync(NpgsqlConnection db,NpgsqlTransaction? tx,string kind,string id,CancellationToken ct)
    {
        string? code=kind=="template"?id:null;
        if(kind=="draft"&&Guid.TryParseExact(id,"D",out var key))
        {
            code=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
                SELECT TemplateCode FROM dbo.ShopListingDraft WHERE DraftKey=@key
                """,new{key},tx,cancellationToken:ct));
            id=key.ToString("D");
        }
        if(code is null)throw new ShopRegistrationException("找不到该协议对应的本店模板或草稿。",404);
        var template=ListingTemplateCatalog.Get(code);
        if(!IsService(template))throw new ShopRegistrationException("该类目没有服务协议。",404);
        return (kind+":"+id,template);
    }

    private static Task<ListingServiceAgreement?> StoredAsync(NpgsqlConnection db,NpgsqlTransaction? tx,string scope,CancellationToken ct)=>
        db.QuerySingleOrDefaultAsync<ListingServiceAgreement>(new CommandDefinition("""
            SELECT Title,Body,Revision FROM dbo.ShopListingServiceAgreement WHERE ScopeKey=@scope
            """,new{scope},tx,cancellationToken:ct));

    private static bool IsService(ListingEditTemplate template)=>template.Code.StartsWith('S');
    private static Task LockAsync(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)=>
        db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028973)",transaction:tx,cancellationToken:ct));

    private static ListingServiceAgreement Default(ListingEditTemplate template)
    {
        var terms=template.Code switch
        {
            "S11" or "S12"=>"基础服务范围及费用、成交结果费、触发事件及核验材料",
            "S13" or "S14"=>"场次、每席价格、核销、场次取消及退票办理方式",
            "S05" or "S06"=>"人员、班次、人工时单价及预付款上限",
            "S08" or "S09" or "S10"=>"材料使用范围、成果清单、金额及修改约定",
            "S15" or "S16"=>"人员、节目或岗位及分项报价、替换条件",
            "S17"=>"拍摄时段、交付格式、次数、作品数量及使用范围",
            "S18"=>"布场和撤场时段、各项金额、材料归属及归还",
            _=>"服务范围、计量单位、客户确认的收费项目及加项条件"
        };
        return new(template.Name+"服务协议",string.Join("\n\n",
            "一、服务范围与安排\n【填写本次服务内容、地点、时间，以及需客户事先提供的条件】",
            $"二、计价与变更\n【填写{terms}】",
            "三、交付与验收\n【填写各项成果、实际计量、交付凭据和客户验收方式】",
            "四、取消、退款及争议\n【填写取消办理、未履约部分的处理、双方留凭据和申请复核的办法】"),0);
    }
}
