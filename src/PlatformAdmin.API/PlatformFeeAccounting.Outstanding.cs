using System.Data;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private sealed record BankOpening(long Revision, decimal Bank);

    private static async Task<PlatformBankBooks> ReadBankBooksAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        DateOnly period, PlatformFeeBankAccount[] banks, PlatformFundsEntry[] movements, CancellationToken ct)
    {
        var opening = await db.QuerySingleOrDefaultAsync<BankOpening>(new CommandDefinition("""
            SELECT revision,bank FROM platform_finance.opening_record WHERE confirmed AND opening_date<@next
            """, new { next = period.AddMonths(1) }, tx, cancellationToken: ct));
        var allocated = (await db.QueryAsync<(long BankId, decimal Amount)>(new CommandDefinition("""
            SELECT bank_id,amount FROM platform_finance.bank_opening_allocation WHERE revision=@revision
            """, new { revision = opening?.Revision }, tx, cancellationToken: ct)))
            .ToDictionary(row => row.BankId, row => row.Amount);
        var history = (await db.QueryAsync<(long BankId, decimal Amount)>(new CommandDefinition("""
            SELECT COALESCE(bank_account_id,0),sum(debit-credit)
            FROM platform_finance.gl_source_entry WHERE account_code='1002' AND posting_date<@period
            GROUP BY bank_account_id
            """, new { period }, tx, cancellationToken: ct))).ToDictionary(row => row.BankId, row => row.Amount);
        var original = opening?.Bank ?? 0;
        var unallocated = original - allocated.Values.Sum();
        var month = movements.ToLookup(row => row.BankId ?? 0);
        PlatformFundsBalance Balance(long id, decimal initial) =>
            new(initial + history.GetValueOrDefault(id), month[id].Sum(row => row.Debit), month[id].Sum(row => row.Credit));
        return new(opening?.Revision, original, unallocated, banks.Select(bank =>
            new PlatformBankBook(bank.Id, allocated.GetValueOrDefault(bank.Id), Balance(bank.Id, allocated.GetValueOrDefault(bank.Id))))
            .ToArray(), Balance(0, unallocated));
    }

    private static async Task<IResult> SaveBankOpeningAsync(PlatformBankOpeningInput input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        if (input.Amounts is null || input.Amounts.Count > 1000 ||
            input.Amounts.Any(row => row.Key <= 0 || !ValidJournalAmount(row.Value)))
            return FundsError("请填写有效银行账户及非负期初金额。");
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var opening = await db.QuerySingleOrDefaultAsync<BankOpening>(new CommandDefinition("""
            SELECT revision,bank FROM platform_finance.opening_record WHERE confirmed AND revision=@Revision FOR UPDATE
            """, new { input.Revision }, tx, cancellationToken: ct));
        if (opening is null) return Results.Conflict(new { detail = "已确认的开账记录不存在，请刷新。" });
        var total = input.Amounts.Values.Sum();
        if (total > opening.Bank) return FundsError("分户期初合计不能超过总账银行期初。");
        var bankIds = input.Amounts.Keys.ToArray();
        var valid = await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            SELECT count(*) FROM platform_finance.bank_account WHERE account_set_id=1 AND id=ANY(@bankIds)
            """, new { bankIds }, tx, cancellationToken: ct));
        if (valid != bankIds.Length) return FundsError("存在无效的银行账户。");
        await db.ExecuteAsync(new CommandDefinition("""
            DELETE FROM platform_finance.bank_opening_allocation WHERE revision=@Revision;
            INSERT INTO platform_finance.bank_opening_allocation(revision,bank_id,amount,actor)
            SELECT @Revision,bank_id,amount,@actor FROM unnest(@bankIds,@amounts) AS split(bank_id,amount)
            WHERE amount>0;
            """, new { input.Revision, bankIds, amounts = bankIds.Select(id => input.Amounts[id]).ToArray(), actor },
            tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReadOutstandingAsync(DateOnly? asOf, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        var day = asOf ?? PlatformFeeReports.Today();
        if (day.Year < 2000 || day > PlatformFeeReports.Today()) return FundsError("请选择有效的往来截止日。");
        return Results.Ok(await BuildOutstandingAsync(day, config, ct));
    }

    private static async Task<PlatformOutstandingReport> BuildOutstandingAsync(DateOnly day, IConfiguration config, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        CommandDefinition Cmd(string sql) => new(sql, new { day }, tx, cancellationToken: ct);
        var items = (await db.QueryAsync<PlatformOutstandingItem>(Cmd("""
            WITH fee AS (
                SELECT e.account_code Account,
                    (array_agg(e.source_number ORDER BY e.posting_date DESC,v.id DESC)
                        FILTER (WHERE v.kind='bill' AND e.debit>0))[1] Document,
                    COALESCE((array_agg(v.reference ORDER BY e.posting_date DESC,v.id DESC)
                        FILTER (WHERE v.kind='bill' AND e.debit>0))[1],'未关联出账原单') Reference,
                    '店铺 #'||v.shop_id Party,min(e.center_key) Center,
                    COALESCE(
                        max(e.posting_date) FILTER (WHERE v.kind='bill' AND e.debit>0),
                        min(e.posting_date)) Opened,
                    sum(CASE WHEN v.kind='bill' THEN e.debit-e.credit ELSE 0 END) Original,
                    sum(CASE WHEN v.kind='receipt' THEN e.credit-e.debit ELSE 0 END) Settled
                FROM platform_finance.gl_source_entry e
                JOIN platform_finance.fee_voucher v ON e.source_number='PFV-'||v.id
                WHERE e.source_kind='fee' AND e.account_code='1122' AND e.posting_date<=@day
                GROUP BY e.account_code,v.shop_id,v.month_start,v.campaign_id
            ), manual AS (
                SELECT l.account_code Account,'PGV-'||root.id Document,COALESCE(root.source_reference,root.summary) Reference,
                    COALESCE(NULLIF(l.auxiliary,''),'未记往来单位') Party,root.center_key Center,
                    root.posting_date Opened,
                    sum(CASE WHEN root.id=original.id THEN signed.amount ELSE 0 END) Original,
                    -sum(CASE WHEN root.id<>original.id THEN signed.amount ELSE 0 END) Settled
                FROM platform_finance.gl_posted_leg l
                JOIN platform_finance.gl_voucher posted ON posted.id=l.id
                JOIN platform_finance.gl_voucher original ON original.id=COALESCE(posted.reversed_voucher,posted.id)
                LEFT JOIN platform_finance.funds_operation op ON op.voucher_id=original.id
                JOIN platform_finance.gl_voucher root ON root.id=COALESCE(op.target_id,original.settles_voucher,original.id)
                CROSS JOIN LATERAL (SELECT CASE WHEN l.account_code='1122' THEN l.debit-l.credit ELSE l.credit-l.debit END amount) signed
                WHERE l.account_code IN ('1122','2202') AND l.posting_date<=@day
                GROUP BY l.account_code,root.id,l.auxiliary
            ), opening AS (
                SELECT account_code Account,source_number Document,'开账余额' Reference,'未拆分到原单' Party,
                    'hq' Center,NULL::date Opened,abs(debit-credit) Original,0::numeric Settled
                FROM platform_finance.gl_opening_entry WHERE account_code IN ('1122','2202') AND opening_date<=@day
            )
            SELECT detail.Account,COALESCE(detail.Document,'—') Document,detail.Reference,detail.Party,
                COALESCE(d.document->>'name',detail.Center) Center,detail.Opened,detail.Original,detail.Settled
            FROM (SELECT * FROM fee UNION ALL SELECT * FROM manual UNION ALL SELECT * FROM opening) detail
            LEFT JOIN community.district d ON d.id::text=detail.Center
            WHERE Original<>Settled ORDER BY Account,Opened NULLS LAST,Document,Party
            """))).ToArray();
        var totals = await db.QuerySingleAsync<(decimal Receivable, decimal Payable)>(Cmd("""
            WITH ledger AS (
                SELECT account_code,debit,credit FROM platform_finance.gl_source_entry WHERE posting_date<=@day
                UNION ALL
                SELECT account_code,debit,credit FROM platform_finance.gl_opening_entry WHERE opening_date<=@day
            )
            SELECT COALESCE(sum(debit-credit) FILTER (WHERE account_code='1122'),0),
                COALESCE(sum(credit-debit) FILTER (WHERE account_code='2202'),0) FROM ledger
            """));
        await tx.CommitAsync(ct);
        return new PlatformOutstandingReport(day, items, totals.Receivable, totals.Payable);
    }
}
