using System.Text.Json;
using Dapper;
using eShop.Platform.AI;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed class AiGuidanceLedger(IConfiguration config)
{
    internal decimal ShopBudget=>Math.Clamp(config.GetValue("AiGuidance:MonthlyShopBudgetCny",1m),0,100m);
    private const string HeadquartersTable="billing.headquarters_voucher_ai_usage";
    private static string Table(int? shop)=>shop.HasValue?"billing.ai_usage":HeadquartersTable;
    private NpgsqlConnection Connection()=>new(config.GetConnectionString("platformdb"));
    internal async Task<OpeningAiAnswer?> ReserveAsync(int? shopId,Guid actor,OpeningAiQuestion input,string hash,string contextHash,GuidanceModelConfig model,decimal reserve,CancellationToken ct)
    {
        var shop=shopId??0;
        var table=Table(shopId);
        await using var db=Connection();await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        // A platform-wide lock makes concurrent shop budgets and the global cap atomic together.
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028909)",transaction:tx,cancellationToken:ct));
        var old=await db.QuerySingleOrDefaultAsync<Replay>(new CommandDefinition($"SELECT actor,request_hash AS Hash,response_json::text AS Response FROM {table} WHERE shop_id=@shop AND request_id=@id",new {shop,id=input.RequestId},tx,cancellationToken:ct));
        if(old is not null)
        {
            if(old.Actor!=actor||old.Hash!=hash)throw new AiGuidanceException(409,"同一请求编号不能用于不同问题或账号。");
            if(old.Response is null)throw new AiGuidanceException(409,"本次请求处理中或用量待核实；不会自动重复调用模型。");
            return JsonSerializer.Deserialize<OpeningAiAnswer>(old.Response)!;
        }
        var start=MonthStart(DateTimeOffset.UtcNow);
        var budget=await db.QuerySingleAsync<Budget>(new CommandDefinition($"""
            SELECT COALESCE(sum(COALESCE(estimated_cost,reserved_cost)) FILTER(WHERE shop_id=@shop),0) AS Shop,
                (SELECT COALESCE(sum(COALESCE(estimated_cost,reserved_cost)),0) FROM billing.ai_usage WHERE created_at>=@start)
                +(SELECT COALESCE(sum(COALESCE(estimated_cost,reserved_cost)),0) FROM billing.headquarters_voucher_ai_usage WHERE created_at>=@start)
                +(SELECT COALESCE(sum(COALESCE(estimated_cost,reserved_cost)),0) FROM billing.personal_ledger_ai_usage WHERE created_at>=@start) AS Platform,
                count(*) FILTER(WHERE shop_id=@shop AND created_at>now()-interval '1 minute') AS Recent
            FROM {table} WHERE created_at>=@start
            """,new {shop,start},tx,cancellationToken:ct));
        var scopeBudget=shopId.HasValue?ShopBudget:Math.Clamp(config.GetValue("AiGuidance:MonthlyHeadquartersVoucherBudgetCny",1m),0,100m);
        if(reserve>0.1m||budget.Shop+reserve>scopeBudget||budget.Platform+reserve>config.GetValue("AiGuidance:MonthlyPlatformBudgetCny",10m)||budget.Recent>=10)
            throw new AiGuidanceException(429,"已达 AI 费用预算或调用频率限制，可继续使用规则帮助。");
        await db.ExecuteAsync(new CommandDefinition($"""
            INSERT INTO {table}(shop_id,request_id,actor,request_hash,context_hash,field_key,provider,model,rules_version,rules_hash,price_version,
                input_rate,cache_rate,output_rate,state,reserved_cost)
            VALUES(@shop,@id,@actor,@hash,@contextHash,@field,@provider,@model,@rules,@rulesHash,@price,@inputRate,@cacheRate,@outputRate,'Pending',@reserve)
            """,new {shop,id=input.RequestId,actor,hash,contextHash,field=input.Field,provider=model.Provider,model=model.Model,rules=AiGuidanceRules.Version,rulesHash=AiGuidanceRules.DocumentHash,
                price=model.Price.Version,inputRate=model.Price.InputPerMillion,cacheRate=model.Price.CachePerMillion,outputRate=model.Price.OutputPerMillion,reserve},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return null;
    }
    internal async Task CompleteAsync(int? shopId,Guid id,OpeningAiAnswer answer,string state,CancellationToken ct)
    {
        await using var db=Connection();
        await db.ExecuteAsync(new CommandDefinition($"""
            UPDATE {Table(shopId)} SET state=@state,input_tokens=@input,cached_input_tokens=@cache,output_tokens=@output,
                estimated_cost=@cost,reserved_cost=0,response_json=CAST(@json AS jsonb)
            WHERE shop_id=@shop AND request_id=@id AND state='Pending'
            """,new {shop=shopId??0,id,state,input=answer.Usage?.InputTokens,cache=answer.Usage?.CachedInputTokens,output=answer.Usage?.OutputTokens,
                cost=answer.EstimatedCost,json=JsonSerializer.Serialize(answer)},cancellationToken:ct));
    }
    internal async Task UncertainAsync(int? shopId,Guid id,CancellationToken ct)
    {
        await using var db=Connection();
        await db.ExecuteAsync(new CommandDefinition($"UPDATE {Table(shopId)} SET state='NeedsReconciliation' WHERE shop_id=@shop AND request_id=@id AND state='Pending'",new {shop=shopId??0,id},cancellationToken:ct));
    }
    internal async Task<ShopAiUsageSummary> UsageAsync(int shop,CancellationToken ct)
    {
        await using var db=Connection();var now=DateTimeOffset.UtcNow;var start=MonthStart(now);
        var sums=await db.QuerySingleAsync<Totals>(new CommandDefinition("""
            SELECT COALESCE(sum(input_tokens),0)::bigint AS Input,COALESCE(sum(cached_input_tokens),0)::bigint AS Cache,COALESCE(sum(output_tokens),0)::bigint AS Output,
                COALESCE(sum(estimated_cost),0) AS Cost,COALESCE(sum(reserved_cost),0) AS Reserved,COALESCE(sum(shop_charge),0) AS Charge
            FROM billing.ai_usage WHERE shop_id=@shop AND created_at>=@start
            """,new {shop,start},cancellationToken:ct));
        var items=await db.QueryAsync<ShopAiUsageRow>(new CommandDefinition("""
            SELECT request_id AS RequestId,field_key AS Field,provider,model,state,created_at AS CreatedAt,input_tokens AS InputTokens,
                cached_input_tokens AS CachedInputTokens,output_tokens AS OutputTokens,estimated_cost AS EstimatedCost,shop_charge AS ShopCharge,
                price_version AS PriceVersion,rules_version AS RulesVersion
            FROM billing.ai_usage WHERE shop_id=@shop AND created_at>=@start ORDER BY created_at DESC LIMIT 30
            """,new {shop,start},cancellationToken:ct));
        return new(shop,now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM"),sums.Input,sums.Cache,sums.Output,sums.Cost,sums.Reserved,sums.Charge,ShopBudget,items.ToArray());
    }
    internal static DateTimeOffset MonthStart(DateTimeOffset now)
    {var local=now.ToOffset(TimeSpan.FromHours(8));return new DateTimeOffset(local.Year,local.Month,1,0,0,0,TimeSpan.FromHours(8)).ToUniversalTime();}
    private sealed record Replay(Guid Actor,string Hash,string? Response);
    private sealed record Budget(decimal Shop,decimal Platform,long Recent);
    private sealed record Totals(long Input,long Cache,long Output,decimal Cost,decimal Reserved,decimal Charge);
}
internal sealed class AiGuidanceException(int status,string message):Exception(message){internal int Status=>status;}
