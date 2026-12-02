using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private sealed record LedgerPeriodState(bool Closed, int Version, DateOnly? Opening, int Drafts,
        DateOnly? PendingPrior, bool LaterClosed, decimal PendingProfit);
    private sealed record CloseLeg(string Center, string Code, decimal Profit);
    private sealed record ClosingVoucher(Guid Id, string Center, string Lines);
    private sealed record ArchiveRow(int Version, Guid Actor, DateTime RecordedAt, decimal NetProfit, string Vouchers, string Digest);
    private sealed record EventRow(int Version, string Action, Guid Actor, string Reason, string Vouchers, DateTime RecordedAt);

    internal static async Task HandleClosedPeriodAsync(HttpContext http, Func<Task> next)
    {
        try { await next(); }
        catch (PostgresException error) when (error.SqlState == "P2501" && !http.Response.HasStarted)
        {
            await Results.Conflict(new { detail = "会计期间已关账，请由平台管理员授权重开后办理。" }).ExecuteAsync(http);
        }
    }

    private static async Task<LedgerPeriodState> ReadPeriodStateAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        DateOnly period, CancellationToken ct) => await db.QuerySingleAsync<LedgerPeriodState>(new CommandDefinition("""
        WITH opening AS (SELECT opening_date FROM platform_finance.opening_record WHERE confirmed)
        SELECT COALESCE((SELECT closed FROM platform_finance.gl_period WHERE period=@period),false) Closed,
            COALESCE((SELECT max(version) FROM platform_finance.gl_period_archive WHERE period=@period),0) Version,
            (SELECT opening_date FROM opening) Opening,
            (SELECT count(*)::int FROM platform_finance.gl_voucher WHERE state='draft' AND posting_date>=@period AND posting_date<@next) Drafts,
            (SELECT min(m.day)::date FROM generate_series(date_trunc('month',(SELECT opening_date FROM opening)::timestamp),
                @period::timestamp - interval '1 month',interval '1 month') m(day)
                WHERE NOT EXISTS(SELECT 1 FROM platform_finance.gl_period p WHERE p.period=m.day::date AND p.closed)) PendingPrior,
            EXISTS(SELECT 1 FROM platform_finance.gl_period WHERE period>@period AND closed) LaterClosed,
            COALESCE((SELECT sum(credit-debit) FROM platform_finance.gl_source_entry
                WHERE posting_date>=@period AND posting_date<@next AND source_kind<>'period-close' AND account_code LIKE '6%'),0) PendingProfit
        """, new { period, next = period.AddMonths(1) }, tx, cancellationToken: ct));

    private static async Task<IResult> ReadLedgerPeriodAsync(string? month, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var state = await ReadPeriodStateAsync(db, tx, period, ct);
        using var rows = await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT version,actor,recorded_at RecordedAt,net_profit NetProfit,to_json(voucher_ids)::text Vouchers,digest
            FROM platform_finance.gl_period_archive WHERE period=@period ORDER BY version DESC;
            SELECT version,action,actor,reason,to_json(voucher_ids)::text Vouchers,recorded_at RecordedAt
            FROM platform_finance.gl_period_event WHERE period=@period ORDER BY id DESC;
            """, new { period }, tx, cancellationToken: ct));
        var archives = (await rows.ReadAsync<ArchiveRow>()).Select(row => new PlatformLedgerArchive(
            row.Version, row.Actor, row.RecordedAt, row.NetProfit, JsonSerializer.Deserialize<Guid[]>(row.Vouchers)!, row.Digest)).ToArray();
        var events = (await rows.ReadAsync<EventRow>()).Select(row => new PlatformLedgerPeriodEvent(
            row.Version, row.Action, row.Actor, row.Reason, JsonSerializer.Deserialize<Guid[]>(row.Vouchers)!, row.RecordedAt)).ToArray();
        await tx.CommitAsync(ct);
        return Results.Ok(new PlatformLedgerPeriod(MonthKey(period), state.Closed, state.Version, state.Opening,
            state.Drafts, state.PendingPrior, state.LaterClosed, state.PendingProfit, archives, events));
    }

    private static string MonthKey(DateOnly period) => period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    private static IResult PeriodConflict(string detail) => Results.Conflict(new { detail });

    private static async Task<IResult> ChangeLedgerPeriodAsync(PlatformLedgerPeriodInput input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        if (string.IsNullOrWhiteSpace(input.Month) || !PlatformFeeReports.TryMonth(input.Month, out var period))
            return PlatformFeeReports.InvalidMonth();
        var reason = input.Reason?.Trim() ?? "";
        if (input.Action is not ("close" or "reopen") || input.Version < 0 || reason.Length is < 2 or > 180)
            return FundsError("请确认操作并填写办理依据或重开原因。");
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var next = period.AddMonths(1);
        var posting = next.AddDays(-1);
        var context = new { period, next, posting };
        await db.ExecuteAsync(new CommandDefinition("""
            SELECT pg_advisory_xact_lock(751028904);
            INSERT INTO platform_finance.gl_period(period) VALUES(@period) ON CONFLICT DO NOTHING;
            SELECT period FROM platform_finance.gl_period WHERE period=@period FOR UPDATE;
            """, context, tx, cancellationToken: ct));
        var state = await ReadPeriodStateAsync(db, tx, period, ct);
        if (state.Version != input.Version) return PeriodConflict("会计期间版本已变化，请刷新。");
        if (state.Opening is not { } opening || opening >= next)
            return PeriodConflict("该期间尚未确认开账。");
        if (state.LaterClosed) return PeriodConflict("后续期间已关账，请从最近已关账期间依次办理。");

        if (input.Action == "reopen")
        {
            if (!state.Closed || state.Version == 0) return PeriodConflict("该期间当前未关账。");
            var reversals = await ReopenLedgerPeriodAsync(db, tx, period, posting, state.Version, actor, ct);
            await InsertLedgerPeriodEventAsync(db, tx, period, state.Version, "reopen", actor, reason, reversals, ct);
        }
        else
        {
            if (state.Closed) return PeriodConflict("该期间已经关账。");
            if (posting >= PlatformFeeReports.Today()) return PeriodConflict("请在会计期间结束后办理关账。");
            if (state.PendingPrior is { } previous) return PeriodConflict($"请先关账 {MonthKey(previous)}。");
            if (state.Drafts > 0) return PeriodConflict($"本期尚有 {state.Drafts} 张草稿，请处理后关账。");
            var unbalanced = await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM platform_finance.gl_source_entry WHERE posting_date<@next
                    GROUP BY center_key HAVING sum(debit)<>sum(credit))
                """, context, tx, cancellationToken: ct));
            if (unbalanced) return PeriodConflict("责任中心试算不平，请先核对分录。");
            var version = state.Version + 1;
            var vouchers = await CloseLedgerProfitAsync(db, tx, period, posting, next, version, actor, ct);
            await ArchiveLedgerPeriodAsync(db, tx, period, next, version, actor, state.PendingProfit, vouchers, ct);
            await InsertLedgerPeriodEventAsync(db, tx, period, version, "close", actor, reason, vouchers, ct);
            await db.ExecuteAsync(new CommandDefinition("UPDATE platform_finance.gl_period SET closed=true WHERE period=@period",
                context, tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<Guid[]> CloseLedgerProfitAsync(NpgsqlConnection db, NpgsqlTransaction tx, DateOnly period,
        DateOnly posting, DateOnly next, int version, Guid actor, CancellationToken ct)
    {
        var legs = await db.QueryAsync<CloseLeg>(new CommandDefinition("""
            SELECT center_key Center,account_code Code,sum(credit-debit) Profit
            FROM platform_finance.gl_source_entry WHERE posting_date>=@period AND posting_date<@next AND account_code LIKE '6%'
            GROUP BY center_key,account_code HAVING sum(credit-debit)<>0 ORDER BY center_key,account_code
            """, new { period, next }, tx, cancellationToken: ct));
        var vouchers = new List<Guid>();
        foreach (var center in legs.GroupBy(row => row.Center))
        {
            var id = Guid.NewGuid();
            var lines = center.Select(row => new PlatformJournalLine(row.Code, null, null,
                Math.Max(row.Profit, 0), Math.Max(-row.Profit, 0))).ToList();
            var profit = center.Sum(row => row.Profit);
            if (profit != 0) lines.Add(new("4103", null, null, Math.Max(-profit, 0), Math.Max(profit, 0)));
            var reference = $"CLOSE-{MonthKey(period)}-{version}-{center.Key}";
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO platform_finance.gl_voucher(id,posting_date,center_key,summary,source_reference,state,actor,lines)
                VALUES(@id,@posting,@center,'月末损益结转',@reference,'posted',@actor,@lines::jsonb);
                INSERT INTO platform_finance.gl_close_voucher(voucher_id,period,version) VALUES(@id,@period,@version);
                """, new { id, posting, center = center.Key, reference, actor, period, version, lines = JsonSerializer.Serialize(lines, JournalStorage) },
                tx, cancellationToken: ct));
            vouchers.Add(id);
        }
        return vouchers.ToArray();
    }

    private static async Task<Guid[]> ReopenLedgerPeriodAsync(NpgsqlConnection db, NpgsqlTransaction tx, DateOnly period,
        DateOnly posting, int version, Guid actor, CancellationToken ct)
    {
        var originals = await db.QueryAsync<ClosingVoucher>(new CommandDefinition("""
            SELECT v.id,v.center_key Center,v.lines::text Lines FROM platform_finance.gl_close_voucher c
            JOIN platform_finance.gl_voucher v ON v.id=c.voucher_id
            WHERE c.period=@period AND c.version=@version ORDER BY v.center_key
            """, new { period, version }, tx, cancellationToken: ct));
        await db.ExecuteAsync(new CommandDefinition("UPDATE platform_finance.gl_period SET closed=false WHERE period=@period",
            new { period }, tx, cancellationToken: ct));
        var reversals = new List<Guid>();
        foreach (var original in originals)
        {
            var id = Guid.NewGuid();
            var reverse = JsonSerializer.Deserialize<PlatformJournalLine[]>(original.Lines, JournalStorage)!
                .Select(row => row with { Debit = row.Credit, Credit = row.Debit });
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO platform_finance.gl_voucher(id,posting_date,center_key,summary,state,actor,reversed_voucher,lines)
                VALUES(@id,@posting,@Center,'重开红冲损益结转','posted',@actor,@original,@lines::jsonb)
                """, new { id, posting, original.Center, actor, original = original.Id, lines = JsonSerializer.Serialize(reverse, JournalStorage) },
                tx, cancellationToken: ct));
            reversals.Add(id);
        }
        return reversals.ToArray();
    }

    private static async Task ArchiveLedgerPeriodAsync(NpgsqlConnection db, NpgsqlTransaction tx, DateOnly period,
        DateOnly next, int version, Guid actor, decimal profit, Guid[] vouchers, CancellationToken ct)
    {
        var payload = await db.QuerySingleAsync<string>(new CommandDefinition("""
            WITH ledger AS (
                SELECT center_key,account_code,posting_date,debit,credit,false opening
                FROM platform_finance.gl_source_entry WHERE posting_date<@next
                UNION ALL
                SELECT 'hq',account_code,opening_date,debit,credit,true
                FROM platform_finance.gl_opening_entry WHERE opening_date<@next
            ), balances AS (
                SELECT center_key,account_code,COALESCE(sum(debit-credit) FILTER (WHERE opening OR posting_date<@period),0) opening,
                    COALESCE(sum(debit) FILTER (WHERE NOT opening AND posting_date>=@period),0) debit,
                    COALESCE(sum(credit) FILTER (WHERE NOT opening AND posting_date>=@period),0) credit,
                    sum(debit-credit) closing
                FROM ledger GROUP BY center_key,account_code
            )
            SELECT jsonb_build_object('period',@period,'version',@version,'netProfit',@profit,'closingVouchers',@vouchers,
                'balances',COALESCE((SELECT jsonb_agg(to_jsonb(b) ORDER BY b.center_key,b.account_code) FROM balances b),'[]'),
                'entries',COALESCE((SELECT jsonb_agg(to_jsonb(e) ORDER BY e.posting_date,e.source_number,e.center_key,e.account_code,e.debit,e.credit,e.auxiliary,e.bank_account_id)
                    FROM platform_finance.gl_source_entry e WHERE e.posting_date>=@period AND e.posting_date<@next),'[]'))::text
            """, new { period, next, version, profit, vouchers }, tx, cancellationToken: ct));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.gl_period_archive(period,version,actor,net_profit,voucher_ids,digest,payload)
            VALUES(@period,@version,@actor,@profit,@vouchers,@digest,@payload)
            """, new { period, version, actor, profit, vouchers, digest, payload }, tx, cancellationToken: ct));
    }

    private static Task InsertLedgerPeriodEventAsync(NpgsqlConnection db, NpgsqlTransaction tx, DateOnly period, int version,
        string action, Guid actor, string reason, Guid[] vouchers, CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.gl_period_event(period,version,action,actor,reason,voucher_ids)
            VALUES(@period,@version,@action,@actor,@reason,@vouchers)
            """, new { period, version, action, actor, reason, vouchers }, tx, cancellationToken: ct));

    private static async Task<IResult> DownloadLedgerArchiveAsync(int version, string? month, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (string.IsNullOrEmpty(month) || !PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        var payload = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT payload FROM platform_finance.gl_period_archive WHERE period=@period AND version=@version
            """, new { period, version }, cancellationToken: ct));
        return payload is null ? Results.NotFound() : Results.File(Encoding.UTF8.GetBytes(payload), "application/json",
            $"platform-ledger-{MonthKey(period)}-v{version}.json");
    }
}
