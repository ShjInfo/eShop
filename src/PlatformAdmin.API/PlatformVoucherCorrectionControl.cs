using System.Text.Json;
using Dapper;
using Npgsql;
using eShop.Shop.API;

namespace eShop.PlatformAdmin.API;

internal sealed class PlatformVoucherCorrectionControl(IConfiguration config):IShopVoucherCorrectionControl
{
    private async Task<NpgsqlConnection> Open(CancellationToken ct)
    {var db=new NpgsqlConnection(config.GetConnectionString("platformdb"));await db.OpenAsync(ct);return db;}
    public async Task<ShopVoucherCorrectionPolicy> PolicyAsync(NpgsqlConnection db,NpgsqlTransaction? tx,CancellationToken ct)
    {
        var accountant=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.ShopStaff t CROSS JOIN dbo.ShopInstance s
                WHERE s.Id=1 AND t.IsActive AND t.Role='Accountant' AND t.GlobalPersonId<>s.OwnerGlobalPersonId)
            """,transaction:tx,cancellationToken:ct));
        var shop=await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT GlobalShopId FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
        await using var platform=await Open(ct);
        // A pending question without a grant is not an enrolled adviser service.
        var advisor=await platform.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.FinancialServiceCase c
                JOIN dbo.FinancialAdvisor a ON a.PersonId::text=c.Payload->'Grant'->>'AdvisorId'
                JOIN dbo.Person p ON p.PersonGuid=a.PersonId
                WHERE c.ShopId=@shop AND c.Payload->>'State'<>'Closed' AND a.Active AND p.Active AND NOT p.Deleted
                    AND (c.Payload->'Grant'->>'ExpiresAt')::timestamptz>CURRENT_TIMESTAMP)
            """,new{shop},cancellationToken:ct));
        var mode=accountant?"Accountant":advisor?"Advisor":"OwnerSelf";
        return new(accountant,advisor,mode,mode switch {
            "Accountant"=>"本店已设会计：提交后由另一人复核，店主最后确认；也可选择已授权顾问。",
            "Advisor"=>"本店已登记有效顾问服务：提交后须对该凭证事项授权顾问独立复核，店主最后确认。",
            _=>"个人店主自主更正：保存更正记录后，由店主核对差额并单独确认入账；平台和店铺双重留痕。"});
    }
    public async Task AuditAsync(NpgsqlConnection db,NpgsqlTransaction? tx,Guid actor,string action,ShopVoucherCorrection item,string phase,CancellationToken ct)
    {
        var shop=await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT GlobalShopId FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
        await using var platform=await Open(ct);
        var original=await db.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT json_build_object('Header',row_to_json(v),'Lines',
                (SELECT json_agg(row_to_json(e)) FROM dbo.VoucherEntry e WHERE e.VoucherId=v.Id))::text
            FROM dbo.Voucher v WHERE v.VoucherKey=@key
            """,new{key=item.OriginalVoucherKey},tx,cancellationToken:ct));
        await platform.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.VoucherCorrectionAudit(ShopId,CorrectionKey,Version,Phase,ActorId,Action,Payload)
            VALUES(@shop,@CorrectionKey,@Version,@phase,@actor,@action,CAST(@json AS jsonb))
            ON CONFLICT(ShopId,CorrectionKey,Version,Phase) DO NOTHING
            """,new{shop,item.CorrectionKey,item.Version,phase,actor,action,json=JsonSerializer.Serialize(new {Correction=item,Original=JsonSerializer.Deserialize<JsonElement>(original!)})},cancellationToken:ct));
    }
}
