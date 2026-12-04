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
        new(((ShopCatalogRepository)context.Items[typeof(ShopCatalogRepository)]!).ConnectionString,
            context.RequestServices.GetRequiredService<ListingTemplateLibrary>(),HostedListingTemplateEndpoints.ShopId(context));
}

internal sealed class ShopListingServiceAgreementRepository(string connectionString, ListingTemplateLibrary library, int shopId)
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

    private async Task<(string Scope,ListingEditTemplate Template)> ResolveAsync(NpgsqlConnection db,NpgsqlTransaction? tx,string kind,string id,CancellationToken ct)
    {
        var template=kind=="template" ? await library.FindActiveAsync(id,shopId,ct) : null;
        if(kind=="draft"&&Guid.TryParseExact(id,"D",out var key))
        {
            var saved=await db.QuerySingleOrDefaultAsync<StoredTemplate>(new CommandDefinition("""
                SELECT TemplateCode,TemplateVersion FROM dbo.ShopListingDraft WHERE DraftKey=@key
                """,new{key},tx,cancellationToken:ct));
            if(saved is not null)template=await library.ReadPinnedAsync(saved.TemplateCode,saved.TemplateVersion,ct);
            id=key.ToString("D");
        }
        if(template is null)throw new ShopRegistrationException("找不到该协议对应的本店模板或草稿。",404);
        if(!IsService(template))throw new ShopRegistrationException("该类目没有服务协议。",404);
        return (kind+":"+id,template);
    }

    private static Task<ListingServiceAgreement?> StoredAsync(NpgsqlConnection db,NpgsqlTransaction? tx,string scope,CancellationToken ct)=>
        db.QuerySingleOrDefaultAsync<ListingServiceAgreement>(new CommandDefinition("""
            SELECT Title,Body,Revision FROM dbo.ShopListingServiceAgreement WHERE ScopeKey=@scope
            """,new{scope},tx,cancellationToken:ct));

    private static bool IsService(ListingEditTemplate template)=>template.Agreement is not null
        ||template.Group is "服务商品" or "场次报名";
    private sealed record StoredTemplate(string TemplateCode,int TemplateVersion);
    private static Task LockAsync(NpgsqlConnection db,NpgsqlTransaction tx,CancellationToken ct)=>
        db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028973)",transaction:tx,cancellationToken:ct));

    private static ListingServiceAgreement Default(ListingEditTemplate template)
    {
        var arrangements=template.Code switch
        {
            "S11" or "S12"=>"【补充可转交的联系人和资料、联系安排、授权撤回后的通知方式】",
            "S13" or "S14"=>"【补充入场地点、迟到处理、场次变更的通知方式】",
            "S05" or "S06"=>"【补充到场联系人、作业条件、休息时段和缺员通知方式】",
            "S08" or "S09" or "S10"=>"【补充材料交接、沟通渠道和返修提交方式】",
            "S15" or "S16"=>"【补充现场联系人、彩排与设备安排、人员替换的通知方式】",
            "S17"=>"【补充拍摄现场联系人、选片或反馈方式、成品保管安排】",
            "S18"=>"【补充场地进出、临时存放、撤场联系人及材料归还地点】",
            "S19"=>"【补充入场条件、停机安排、材质限制及清洁后复检方法】",
            "S20"=>"【补充办理方要求、资料归还及无法受理时的通知方式】",
            "S21"=>"【补充钥匙保管、走失防范、异常联系人及通知方式】",
            "S22"=>"【补充源资料交接、留存期限与返工沟通方式】",
            "S23"=>"【补充场地进入授权、影响巡检的情况与异常反馈方式】",
            "S24"=>"【补充每次预约的提前期、替代时段和剩余次数核对方式】",
            "S25"=>"【补充使用限制、搬运责任、按时归还及状态争议处理】",
            "S26"=>"【补充巡检窗口、故障联系人及停机维护通知方式】",
            "S27"=>"【补充紧急联系人、替代照护或保管、退出与移交安排】",
            _=>"【补充现场联系人、进出要求、交接地点和特殊注意事项】"
        };
        return new(template.Name+"补充条款",string.Join("\n\n",
            $"交接与沟通\n{arrangements}",
            "取消、改期及争议\n【补充通知方式和申请途径。已交付和未交付项目按约定及平台规则分别处理。】"),0);
    }
}
