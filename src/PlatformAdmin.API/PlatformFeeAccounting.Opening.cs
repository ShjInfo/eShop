using System.Data;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private const string OpeningColumns="""
        revision,opening_date::timestamp OpeningDate,cash,bank,receivable,merchant_payable MerchantPayable,
        other_assets OtherAssets,other_liabilities OtherLiabilities,equity,confirmed,actor,recorded_at RecordedAt
        """;

    private static async Task<IResult> OpeningAsync(HttpContext http,PlatformAdminRepository repository,
        IConfiguration config,CancellationToken ct)
    {
        if(await PlatformFeeReports.FinanceActorAsync(http,repository,ct) is null)return Results.Forbid();
        await using var db=new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var name=await db.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT legal_name FROM platform_finance.account_set WHERE id=1",transaction:tx,cancellationToken:ct));
        var record=await db.QuerySingleOrDefaultAsync<PlatformOpeningRecord>(new CommandDefinition(
            "SELECT "+OpeningColumns+" FROM platform_finance.opening_record ORDER BY revision DESC LIMIT 1",
            transaction:tx,cancellationToken:ct));
        var boundary=record?.OpeningDate??PlatformFeeReports.Today().ToDateTime(TimeOnly.MinValue);
        var prior=await db.QuerySingleAsync<OpeningHistory>(new CommandDefinition("""
            SELECT COALESCE(sum(CASE WHEN kind='bill' THEN transaction_fee+tool_fee+groupbuy_fee ELSE -cash_amount END),0) Receivable,
                COALESCE(sum(cash_amount),0) Receipts
            FROM platform_finance.fee_voucher WHERE posting_date<@boundary
            """,new{boundary},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return Results.Ok(new PlatformOpeningStatus(name,record,prior.Receivable,prior.Receipts));
    }

    private static async Task<IResult> SaveOpeningAsync(PlatformOpeningInput input,HttpContext http,
        PlatformAdminRepository repository,IConfiguration config,CancellationToken ct)
    {
        if(await PlatformFeeReports.ActorAsync(http,repository,ct) is not {} actor)return Results.Forbid();
        var amounts=new[]{input.Cash,input.Bank,input.Receivable,input.MerchantPayable,input.OtherAssets,input.OtherLiabilities,input.Equity};
        if(input.Revision<0||input.OpeningDate.Year<2000||input.OpeningDate>PlatformFeeReports.Today()||
            amounts.Any(x=>(x>99999999999999999999m||x< -99999999999999999999m)||decimal.Round(x,2)!=x)||amounts.Take(6).Any(x=>x<0))
            return Results.BadRequest(new{detail="请填写有效开账日期与两位小数金额，资产和负债金额须非负。"});
        if(input.Confirm&&input.Cash+input.Bank+input.Receivable+input.OtherAssets!=input.MerchantPayable+input.OtherLiabilities+input.Equity)
            return Results.Conflict(new{detail="期初资产与负债、权益不平衡，须核对后确认。"});
        await using var db=new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var name=await db.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT legal_name FROM platform_finance.account_set WHERE id=1 FOR UPDATE",transaction:tx,cancellationToken:ct));
        if(string.IsNullOrWhiteSpace(name))return Results.Conflict(new{detail="请先确认平台签约主体。"});
        var prior=await db.QuerySingleOrDefaultAsync<PlatformOpeningRecord>(new CommandDefinition(
            "SELECT "+OpeningColumns+" FROM platform_finance.opening_record ORDER BY revision DESC LIMIT 1",
            transaction:tx,cancellationToken:ct));
        if(prior?.Confirmed==true){
            var same=prior.OpeningDate==input.OpeningDate.ToDateTime(TimeOnly.MinValue)&&
                prior.Cash==input.Cash&&prior.Bank==input.Bank&&prior.Receivable==input.Receivable&&
                prior.MerchantPayable==input.MerchantPayable&&prior.OtherAssets==input.OtherAssets&&
                prior.OtherLiabilities==input.OtherLiabilities&&prior.Equity==input.Equity;
            if(input.Confirm&&same&&(input.Revision==prior.Revision||input.Revision==prior.Revision-1))
                return Results.NoContent();
            return Results.Conflict(new{detail="平台财务期初已确认，当前入口不能覆盖。"});
        }
        if(input.Revision!=(prior?.Revision??0))return Results.Conflict(new{detail="期初草稿已更新，请刷新后核对。"});
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.opening_record(revision,opening_date,cash,bank,receivable,merchant_payable,
                other_assets,other_liabilities,equity,confirmed,actor)
            VALUES(@revision,@OpeningDate,@Cash,@Bank,@Receivable,@MerchantPayable,@OtherAssets,@OtherLiabilities,@Equity,@Confirm,@actor)
            """,new{revision=input.Revision+1,input.OpeningDate,input.Cash,input.Bank,input.Receivable,input.MerchantPayable,
                input.OtherAssets,input.OtherLiabilities,input.Equity,input.Confirm,actor},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
    private sealed record OpeningHistory(decimal Receivable,decimal Receipts);
}
