using Dapper;
using eShop.Platform.AI;
using Npgsql;

namespace eShop.PlatformAdmin.API;

// Uses the same billing table, advisory lock and budgets as ledger guidance. No request/answer bodies are persisted.
internal interface ILedgerRecognitionUsage
{
    Task ReserveAsync(Guid actor, Guid id, string requestHash, string version, string rulesHash, GuidanceModelConfig model, decimal reserve, CancellationToken ct);
    Task CompleteAsync(Guid actor, Guid id, AiTokenUsage? usage, decimal? cost, string state, CancellationToken ct);
}
internal sealed class LedgerRecognitionUsage(IConfiguration config) : ILedgerRecognitionUsage
{
    private NpgsqlConnection Connection() => new(config.GetConnectionString("platformdb"));
    public async Task ReserveAsync(Guid actor, Guid id, string requestHash, string version, string rulesHash, GuidanceModelConfig model, decimal reserve, CancellationToken ct)
    {
        await using var db = Connection(); await db.OpenAsync(ct); await using var tx = await db.BeginTransactionAsync(ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028909)", transaction: tx, cancellationToken: ct));
        if (await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM billing.personal_ledger_ai_usage WHERE actor=@actor AND request_id=@id)", new { actor, id }, tx, cancellationToken: ct)))
            throw new AiGuidanceException(409, "请求已处理、处理中或用量待对账；请勿重复调用。已过期的结果不会自动重新调用模型。");
        var start = AiGuidanceLedger.MonthStart(DateTimeOffset.UtcNow);
        var budget = await db.QuerySingleAsync<Budget>(new CommandDefinition("""
            SELECT COALESCE(sum(COALESCE(estimated_cost,reserved_cost)) FILTER(WHERE actor=@actor),0) AS Person,
              COALESCE(sum(COALESCE(estimated_cost,reserved_cost)),0)+(SELECT COALESCE(sum(COALESCE(estimated_cost,reserved_cost)),0) FROM billing.ai_usage WHERE created_at>=@start) AS Platform,
              count(*) FILTER(WHERE actor=@actor AND created_at>now()-interval '1 minute') AS Recent
            FROM billing.personal_ledger_ai_usage WHERE created_at>=@start
            """, new { actor, start }, tx, cancellationToken: ct));
        if (reserve > .1m || budget.Person + reserve > Math.Clamp(config.GetValue("AiGuidance:MonthlyPersonalBudgetCny", .2m), 0, 10m) ||
            budget.Platform + reserve > config.GetValue("AiGuidance:MonthlyPlatformBudgetCny", 10m) || budget.Recent >= 8)
            throw new AiGuidanceException(429, "已达到AI用量预算或频率限制，可继续本机识别和手工记账。");
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO billing.personal_ledger_ai_usage(actor,request_id,request_hash,context_hash,scene,rules_version,rules_hash,
              provider,model,price_version,input_rate,cache_rate,output_rate,state,reserved_cost)
            VALUES(@actor,@id,@requestHash,@requestHash,'ledger-recognition',@version,@rulesHash,@provider,@model,@price,@input,@cache,@output,'Pending',@reserve)
            """, new { actor, id, requestHash, version, rulesHash, provider = model.Provider, model = model.Model, price = model.Price.Version,
            input = model.Price.InputPerMillion, cache = model.Price.CachePerMillion, output = model.Price.OutputPerMillion, reserve }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
    }
    public async Task CompleteAsync(Guid actor, Guid id, AiTokenUsage? usage, decimal? cost, string state, CancellationToken ct)
    {
        await using var db = Connection();
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE billing.personal_ledger_ai_usage SET state=@state,input_tokens=@input,cached_input_tokens=@cache,output_tokens=@output,
              estimated_cost=@cost,reserved_cost=CASE WHEN @state='NeedsReconciliation' THEN reserved_cost ELSE 0 END,
              response_json='{"workflow":"ledger-recognition","retainedContent":false}'::jsonb
            WHERE actor=@actor AND request_id=@id AND state='Pending'
            """, new { actor, id, state, input = usage?.InputTokens, cache = usage?.CachedInputTokens, output = usage?.OutputTokens, cost }, cancellationToken: ct));
    }
    private sealed record Budget(decimal Person, decimal Platform, long Recent);
}
