using System.Text.Json;
using Dapper;
using eShop.Platform.Finance;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed class FinancialServices(IConfiguration config,IFinancialServiceContext context)
{
    private static DateTimeOffset Now=>DateTimeOffset.UtcNow;
    internal static ShopOperationException Denied(string text="没有此事项的有效授权。")=>new(text,403,"financial_service_forbidden");
    private static ShopOperationException Invalid(string text)=>new(text,400,"validation_error");
    private static ShopOperationException Conflict()=>new("事项已变化，请刷新后再操作。",409,"financial_service_conflict");
    private static string Clean(string? text,int max)=>!string.IsNullOrWhiteSpace(text)&&text.Trim().Length<=max?text.Trim():throw Invalid($"请填写有效内容（最多{max}字）。");
    private async Task<NpgsqlConnection> Open(CancellationToken ct)
    {var db=new NpgsqlConnection(config.GetConnectionString("platformdb"));await db.OpenAsync(ct);return db;}
    private static CommandDefinition Cmd(string sql,object? args,NpgsqlTransaction? tx,CancellationToken ct)=>new(sql,args,tx,cancellationToken:ct);
    private static async Task<FinancialServiceCase> Read(NpgsqlConnection db,NpgsqlTransaction? tx,Guid id,CancellationToken ct,bool locked=false)
    {
        var json=await db.ExecuteScalarAsync<string>(Cmd("SELECT Payload::text FROM dbo.FinancialServiceCase WHERE Id=@id"+(locked?" FOR UPDATE":""),new{id},tx,ct));
        return json is null?throw new ShopOperationException("事项不存在。",404,"not_found"):JsonSerializer.Deserialize<FinancialServiceCase>(json)!;
    }
    private static async Task Save(NpgsqlConnection db,NpgsqlTransaction tx,FinancialServiceCase item,Guid actor,string action,CancellationToken ct)
    {
        var json=JsonSerializer.Serialize(item);
        await db.ExecuteAsync(Cmd("UPDATE dbo.FinancialServiceCase SET Payload=CAST(@json AS jsonb) WHERE Id=@Id",new{item.Id,json},tx,ct));
        await db.ExecuteAsync(Cmd("INSERT INTO dbo.FinancialServiceAudit(CaseId,ActorId,Action,Payload) VALUES(@Id,@actor,@action,CAST(@json AS jsonb))",new{item.Id,actor,action,json},tx,ct));
    }
    private static FinancialServiceCase Event(FinancialServiceCase item,Guid actor,string action,string detail)=>item with {
        Version=item.Version+1,Events=[..item.Events,new(action,actor,detail,Now)]};
    private async Task Owner(FinancialServiceCase item,int shop,Guid actor,CancellationToken ct)
    {
        if(item.ShopId!=shop||item.OwnerId!=actor)throw Denied();
        await context.OwnerAsync(shop,actor,ct);
    }
    private static void Version(FinancialServiceCase item,long version)
    {if(item.Version!=version||item.State=="Closed")throw Conflict();}
    private static async Task<FinancialAdvisor> Advisor(NpgsqlConnection db,NpgsqlTransaction? tx,Guid actor,CancellationToken ct,bool locked=false)
        =>await db.QuerySingleOrDefaultAsync<FinancialAdvisor>(Cmd("""
            SELECT a.PersonId,a.Name,a.Specialty,a.Active FROM dbo.FinancialAdvisor a JOIN dbo.Person p ON p.PersonGuid=a.PersonId
            WHERE a.PersonId=@actor AND a.Active AND p.Active AND NOT p.Deleted
            """+(locked?" FOR SHARE OF a,p":""),new{actor},tx,ct))??throw Denied("顾问资格未登记或已停用。");
    private static async Task<FinancialServiceGrant> Authorized(NpgsqlConnection db,NpgsqlTransaction? tx,FinancialServiceCase item,Guid actor,CancellationToken ct)
    {
        await Advisor(db,tx,actor,ct,tx is not null);
        return item.State!="Closed"&&item.Grant is {} grant&&grant.AdvisorId==actor&&grant.ExpiresAt>Now?grant:throw Denied();
    }
    internal async Task<FinancialAdvisor[]> Advisors(CancellationToken ct)
    {
        await using var db=await Open(ct);
        return (await db.QueryAsync<FinancialAdvisor>(Cmd("""
            SELECT a.PersonId,a.Name,a.Specialty,a.Active FROM dbo.FinancialAdvisor a JOIN dbo.Person p ON p.PersonGuid=a.PersonId
            WHERE a.Active AND p.Active AND NOT p.Deleted ORDER BY a.Name
            """,null,null,ct))).ToArray();
    }
    internal async Task<FinancialAdvisor> Register(Guid actor,FinancialAdvisorRegistration input,CancellationToken ct)
    {
        var username=Clean(input.Username,200);var name=Clean(input.Name,80);var specialty=Clean(input.Specialty,200);
        await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var person=await db.ExecuteScalarAsync<Guid?>(Cmd("SELECT PersonGuid FROM dbo.Person WHERE lower(Username)=lower(@username) AND Active AND NOT Deleted FOR SHARE",new{username},tx,ct))
            ??throw Invalid("未找到有效的已注册账号。");
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.FinancialAdvisor(PersonId,Name,Specialty,Active,UpdatedBy) VALUES(@person,@name,@specialty,@Active,@actor)
            ON CONFLICT(PersonId) DO UPDATE SET Name=EXCLUDED.Name,Specialty=EXCLUDED.Specialty,Active=EXCLUDED.Active,UpdatedBy=EXCLUDED.UpdatedBy,UpdatedAt=CURRENT_TIMESTAMP
            """,new{person,name,specialty,input.Active,actor},tx,ct));
        var result=new FinancialAdvisor(person,name,specialty,input.Active);
        await db.ExecuteAsync(Cmd("INSERT INTO dbo.FinancialServiceAudit(ActorId,Action,Payload) VALUES(@actor,'AdvisorRegistration',CAST(@json AS jsonb))",new{actor,json=JsonSerializer.Serialize(result)},tx,ct));
        await tx.CommitAsync(ct);return result;
    }
    internal async Task<FinancialServiceCase[]> List(int shop,Guid actor,CancellationToken ct)
    {
        await context.OwnerAsync(shop,actor,ct);await using var db=await Open(ct);
        var values=await db.QueryAsync<string>(Cmd("SELECT Payload::text FROM dbo.FinancialServiceCase WHERE ShopId=@shop AND OwnerId=@actor ORDER BY Payload->>'CreatedAt' DESC LIMIT 50",new{shop,actor},null,ct));
        return values.Select(v=>JsonSerializer.Deserialize<FinancialServiceCase>(v)!).ToArray();
    }
    internal async Task<FinancialServiceCase[]> Inbox(Guid actor,CancellationToken ct)
    {
        await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);await Advisor(db,tx,actor,ct,true);
        var rows=await db.QueryAsync<string>(Cmd("""
            SELECT Payload::text FROM dbo.FinancialServiceCase WHERE Payload->'Grant'->>'AdvisorId'=@advisor
            AND Payload->>'State'<>'Closed' AND (Payload->'Grant'->>'ExpiresAt')::timestamptz>CURRENT_TIMESTAMP
            ORDER BY Payload->>'CreatedAt' DESC LIMIT 50 FOR UPDATE
            """,new{advisor=actor.ToString()},tx,ct));
        var items=rows.Select(v=>JsonSerializer.Deserialize<FinancialServiceCase>(v)!).ToArray();
        foreach(var item in items){await Authorized(db,tx,item,actor,ct);await Save(db,tx,item,actor,"ReadQuestion",ct);}
        await tx.CommitAsync(ct);return items;
    }
    internal async Task<FinancialServiceCase> Create(int shop,Guid actor,FinancialServiceCreate input,CancellationToken ct)
    {
        var shopName=await context.OwnerAsync(shop,actor,ct);
        var subject=Clean(input.Subject,80);var question=Clean(input.Question,2000);
        if(input.Id==Guid.Empty||input.CorrectionKey is not null&&input.VoucherKey is null)throw Invalid("请选择正确的关联凭证。");
        if(input.VoucherKey is {} voucher)await context.MaterialAsync(shop,voucher,input.CorrectionKey,ct);
        await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(Cmd("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))",new{key=input.Id.ToString()},tx,ct));
        var exists=await db.ExecuteScalarAsync<bool>(Cmd("SELECT EXISTS(SELECT 1 FROM dbo.FinancialServiceCase WHERE Id=@Id)",input,tx,ct));
        if(exists)
        {
            var old=await Read(db,tx,input.Id,ct);
            if(old.ShopId!=shop||old.OwnerId!=actor||old.Subject!=subject||old.Question!=question||old.VoucherKey!=input.VoucherKey||old.CorrectionKey!=input.CorrectionKey)throw Conflict();
            return old;
        }
        var item=new FinancialServiceCase(input.Id,shop,shopName,actor,subject,question,input.VoucherKey,input.CorrectionKey,1,"AwaitingAdvisor",Now,null,[],[new("Create",actor,"店主发起咨询，尚未授权顾问。",Now)]);
        await db.ExecuteAsync(Cmd("INSERT INTO dbo.FinancialServiceCase(Id,ShopId,OwnerId,Payload) VALUES(@Id,@ShopId,@OwnerId,CAST(@json AS jsonb))",new{item.Id,item.ShopId,item.OwnerId,json=JsonSerializer.Serialize(item)},tx,ct));
        await Save(db,tx,item,actor,"Create",ct);await tx.CommitAsync(ct);return item;
    }
    internal async Task<FinancialServiceCase> Grant(int shop,Guid id,Guid actor,FinancialServiceGrantRequest input,CancellationToken ct)
    {
        await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);var item=await Read(db,tx,id,ct,true);
        await Owner(item,shop,actor,ct);Version(item,input.Version);
        if(input.AdvisorId==actor)throw Denied("不能将本人的事项授权给本人担任顾问。");
        var advisor=await Advisor(db,tx,input.AdvisorId,ct,true);
        if(input.ExpiresAt<=Now||input.ExpiresAt>Now.AddDays(30)||input.DocumentKeys is null||input.DocumentKeys.Length>5)throw Invalid("授权有效期须在未来30天以内，原单文件最多5份。");
        if((input.ReadVoucher||input.DocumentKeys.Length>0||input.AllowReview)&&item.VoucherKey is null)throw Invalid("请先关联一张本店凭证。");
        if(input.AllowReview&&(!input.ReadVoucher||item.CorrectionKey is null))throw Invalid("独立复核须关联更正申请并允许读取对应凭证。");
        if(item.VoucherKey is {} voucher)
        {
            var material=await context.MaterialAsync(shop,voucher,item.CorrectionKey,ct);
            if(input.DocumentKeys.Any(key=>material.Voucher?.Documents?.All(d=>d.DocumentKey!=key)!=false))throw Invalid("原单文件不属于该凭证。");
            if(input.AllowReview&&(material.Correction?.State!="Submitted"||material.Correction.SubmittedBy==input.AdvisorId))throw Denied("仅可授权另一人复核待复核申请。");
        }
        var grant=new FinancialServiceGrant(input.AdvisorId,advisor.Name,input.ReadVoucher,input.DocumentKeys.Distinct().ToArray(),input.AllowReview,input.ExpiresAt);
        item=Event(item with {Grant=grant,State="Authorized"},actor,"Grant",$"授权 {advisor.Name}；凭证读取：{input.ReadVoucher}；原单文件：{string.Join(',',grant.DocumentKeys)}；独立复核：{input.AllowReview}；截至 {input.ExpiresAt:O}。");
        await Save(db,tx,item,actor,"Grant",ct);await tx.CommitAsync(ct);return item;
    }
    internal async Task<FinancialServiceCase> OwnerAction(int shop,Guid id,Guid actor,long version,string action,CancellationToken ct)
    {
        await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);var item=await Read(db,tx,id,ct,true);
        await Owner(item,shop,actor,ct);Version(item,version);
        item=action switch {
            "revoke"=>Event(item with {Grant=null,State="AwaitingAdvisor"},actor,"Revoke","店主收回授权。"),
            "acknowledge" when item.Advice.Length>0=>Event(item with {State="Acknowledged"},actor,"Acknowledge","店主已阅建议；未修改账目。"),
            "close"=>Event(item with {Grant=null,State="Closed"},actor,"Close","店主结束事项并收回授权。"),_=>throw Invalid("操作不适用于当前事项。")};
        await Save(db,tx,item,actor,action,ct);await tx.CommitAsync(ct);return item;
    }
    internal async Task<FinancialServiceMaterial> Material(Guid id,Guid actor,CancellationToken ct)
    {
        await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);var item=await Read(db,tx,id,ct,true);
        var grant=await Authorized(db,tx,item,actor,ct);
        if(item.VoucherKey is not {} voucher||!grant.ReadVoucher)
        {await Save(db,tx,item,actor,"ReadQuestion",ct);await tx.CommitAsync(ct);return new(null,null);}
        var material=await context.MaterialAsync(item.ShopId,voucher,grant.AllowReview?item.CorrectionKey:null,ct);
        await Save(db,tx,item,actor,"ReadMaterial",ct);await tx.CommitAsync(ct);
        return material with {Voucher=material.Voucher! with {Documents=material.Voucher!.Documents?.Where(d=>grant.DocumentKeys.Contains(d.DocumentKey)).ToArray()}};
    }
    internal async Task<ShopVoucherDocumentUpload> Document(Guid id,Guid document,Guid actor,CancellationToken ct)
    {
        await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);var item=await Read(db,tx,id,ct,true);
        var grant=await Authorized(db,tx,item,actor,ct);
        if(item.VoucherKey is not {} voucher||!grant.DocumentKeys.Contains(document))throw Denied("该原单文件不在授权范围内。");
        var result=await context.DocumentAsync(item.ShopId,voucher,document,ct);await Save(db,tx,item,actor,"ReadDocument",ct);await tx.CommitAsync(ct);return result;
    }
    internal async Task<FinancialServiceCase> Advise(Guid id,Guid actor,FinancialServiceAdviceRequest input,CancellationToken ct)
    {
        var text=Clean(input.Text,3000);await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);var item=await Read(db,tx,id,ct,true);
        await Authorized(db,tx,item,actor,ct);Version(item,input.Version);var advisor=await Advisor(db,tx,actor,ct,true);
        if(item.Advice.Length>=50)throw Invalid("本事项已达到50条指导意见，请由店主结束后按新问题另建事项。");
        item=Event(item with {State="Guided",Advice=[..item.Advice,new(actor,advisor.Name,text,Now)]},actor,"Advice","顾问提供指导，未改账。");
        await Save(db,tx,item,actor,"Advice",ct);await tx.CommitAsync(ct);return item;
    }
    internal async Task<FinancialServiceCase> Review(Guid id,Guid actor,FinancialServiceReviewRequest input,CancellationToken ct)
    {
        var note=Clean(input.Note,400);await using var db=await Open(ct);await using var tx=await db.BeginTransactionAsync(ct);var item=await Read(db,tx,id,ct,true);
        var grant=await Authorized(db,tx,item,actor,ct);Version(item,input.Version);
        if(!grant.AllowReview||item.VoucherKey is not {} voucher||item.CorrectionKey is not {} correction||item.Advice.Any(a=>a.AuthorId==actor))
            throw Denied("须单独授权独立复核；提供本事项建议的人不能复核本事项。");
        var result=await context.ReviewAsync(item.ShopId,voucher,correction,actor,input with {Note=note},ct);
        item=Event(item with {State="Reviewed",ReviewResult=result},actor,"Review",$"独立复核：{(result=="Approved"?"通过":"退回")}；未入账。意见：{note}");
        await Save(db,tx,item,actor,"Review",ct);await tx.CommitAsync(ct);return item;
    }
}
