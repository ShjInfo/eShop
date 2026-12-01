using System.Data;
using System.Globalization;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private sealed record LedgerBucket(string? Center, string Code, decimal Opening, decimal Debit, decimal Credit,
        decimal YearDebit, decimal YearCredit);
    private sealed record LedgerVoucherHeader(DateOnly Date, string Center, string Reference, string Description,
        DateOnly SourcePeriod, string? Related);

    private static async Task<IResult> ReadLedgerAsync(string? month, string? center, string? account, string? view, string? item, int? page,
        HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        if (view is not (null or "general" or "detail" or "sequence" or "balance" or "trial" or "auxiliary") ||
            page is < 1 or > 100000 || item is { Length: > 182 })
            return FundsError("账表或页码无效。");
        center = string.IsNullOrEmpty(center) ? null : center;
        account = string.IsNullOrEmpty(account) ? null : account;
        const int pageSize = 100;
        var args = new
        {
            period, next = period.AddMonths(1), year = new DateOnly(period.Year, 1, 1), center, account,
            skip = ((page ?? 1) - 1) * pageSize, take = pageSize + 1
        };
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        CommandDefinition Cmd(string sql) => new(sql, args, tx, cancellationToken: ct);
        var accounts = (await db.QueryAsync<PlatformLedgerOption>(Cmd("""
            SELECT code Key,name Label FROM platform_finance.gl_account ORDER BY code
            """))).ToArray();
        var buckets = (await db.QueryAsync<LedgerBucket>(Cmd("""
            WITH ledger AS (
                SELECT center_key,account_code,posting_date,debit,credit,false initial
                FROM platform_finance.gl_source_entry WHERE posting_date<@next
                UNION ALL
                SELECT 'hq',account_code,opening_date,debit,credit,true
                FROM platform_finance.gl_opening_entry WHERE opening_date<@next
            )
            SELECT center_key Center,account_code Code,
                COALESCE(sum(debit-credit) FILTER (WHERE initial OR posting_date<@period),0) Opening,
                COALESCE(sum(debit) FILTER (WHERE NOT initial AND posting_date>=@period),0) Debit,
                COALESCE(sum(credit) FILTER (WHERE NOT initial AND posting_date>=@period),0) Credit,
                COALESCE(sum(debit) FILTER (WHERE NOT initial AND posting_date>=@year),0) YearDebit,
                COALESCE(sum(credit) FILTER (WHERE NOT initial AND posting_date>=@year),0) YearCredit
            FROM ledger GROUP BY GROUPING SETS ((center_key,account_code),(account_code)) ORDER BY account_code
            """))).ToLookup(row => row.Center);
        var centers = (await db.QueryAsync<PlatformLedgerOption>(Cmd("""
            SELECT 'hq' Key,'总部' Label
            UNION ALL SELECT id::text,COALESCE(document->>'name',id::text) FROM community.district
            UNION ALL SELECT 'unassigned','未归属'
            """))).ToDictionary(row => row.Key, StringComparer.Ordinal);
        foreach (var group in buckets.Where(group => group.Key is not null))
            centers.TryAdd(group.Key!, new(group.Key!, group.Key!));
        if (center is not null && !centers.ContainsKey(center) || account is not null && !accounts.Any(item => item.Key == account))
            return FundsError("请选择账套中的责任中心和会计科目。");
        var orderedCenters = centers.Values.OrderBy(item => item.Key switch { "hq" => 0, "unassigned" => 2, _ => 1 })
            .ThenBy(item => item.Label, StringComparer.Ordinal).ToArray();
        var platform = buckets[null].ToDictionary(row => row.Code);
        var splitByCode = buckets.Where(group => group.Key is not null).SelectMany(group => group).ToLookup(row => row.Code);
        var consolidated = splitByCode.Select(group => new LedgerBucket(null, group.Key, group.Sum(item => item.Opening),
            group.Sum(item => item.Debit), group.Sum(item => item.Credit), group.Sum(item => item.YearDebit),
            group.Sum(item => item.YearCredit))).ToDictionary(row => row.Code);
        var differences = platform.Values.Count(row =>
        {
            var split = consolidated.GetValueOrDefault(row.Code);
            return split is null || row != split;
        });
        var byAccount = buckets[center].ToDictionary(row => row.Code);
        var balances = accounts.Where(item => byAccount.ContainsKey(item.Key)).Select(item =>
        {
            var row = byAccount[item.Key];
            return new PlatformLedgerBalance(row.Code, item.Label, row.Opening, row.Debit, row.Credit, row.YearDebit, row.YearCredit);
        }).ToArray();
        var entries = Array.Empty<PlatformLedgerEntry>();
        var auxiliary = Array.Empty<PlatformAuxiliaryBalance>();
        var auxiliaryReconciled = true;
        var accountTotal = account is null ? null : byAccount.GetValueOrDefault(account);
        if (view == "auxiliary" && account is not null)
        {
            auxiliary = (await db.QueryAsync<PlatformAuxiliaryBalance>(Cmd("""
                WITH ledger AS (
                    SELECT COALESCE(trim(auxiliary),'') Auxiliary,posting_date,debit,credit,false initial
                    FROM platform_finance.gl_source_entry
                    WHERE account_code=@account AND posting_date<@next AND (@center::text IS NULL OR center_key=@center)
                    UNION ALL
                    SELECT '',opening_date,debit,credit,true FROM platform_finance.gl_opening_entry
                    WHERE account_code=@account AND opening_date<@next AND (@center::text IS NULL OR @center='hq')
                )
                SELECT Auxiliary,COALESCE(sum(debit-credit) FILTER (WHERE initial OR posting_date<@period),0) Opening,
                    COALESCE(sum(debit) FILTER (WHERE NOT initial AND posting_date>=@period),0) Debit,
                    COALESCE(sum(credit) FILTER (WHERE NOT initial AND posting_date>=@period),0) Credit
                FROM ledger GROUP BY Auxiliary ORDER BY Auxiliary
                """))).ToArray();
            auxiliaryReconciled = auxiliary.Sum(row => row.Opening) == (accountTotal?.Opening ?? 0) &&
                auxiliary.Sum(row => row.Debit) == (accountTotal?.Debit ?? 0) &&
                auxiliary.Sum(row => row.Credit) == (accountTotal?.Credit ?? 0);
        }
        var filterAux = view == "auxiliary" && item is not null;
        var auxKey = item is not null && item.StartsWith("v:", StringComparison.Ordinal) ? item[2..] : "";
        if (account is not null && (view == "detail" || filterAux) || view == "sequence")
        {
            var detail = view != "sequence";
            var opening = filterAux ? auxiliary.FirstOrDefault(row => row.Auxiliary == auxKey)?.Opening ?? 0 :
                detail ? accountTotal?.Opening ?? 0 : 0;
            entries = (await db.QueryAsync<PlatformLedgerEntry>(new CommandDefinition("""
                WITH day_books AS (
                    SELECT e.posting_date Date,e.source_number Voucher,e.center_key Center,sum(e.debit) Debit,sum(e.credit) Credit
                    FROM platform_finance.gl_source_entry e
                    WHERE e.posting_date>=@period AND e.posting_date<@next
                      AND (@center::text IS NULL OR e.center_key=@center) AND (NOT @detail OR e.account_code=@account)
                      AND (NOT @filterAux OR COALESCE(trim(e.auxiliary),'')=@auxKey)
                    GROUP BY e.posting_date,e.source_number,e.center_key
                )
                SELECT Date,Voucher,Center,Debit,Credit,@opening+sum(Debit-Credit)
                    OVER(ORDER BY Date,Voucher,Center ROWS UNBOUNDED PRECEDING) Balance
                FROM day_books ORDER BY Date,Voucher,Center LIMIT @take OFFSET @skip
                """, new { args.period, args.next, args.center, args.account, args.take, args.skip, opening, detail, filterAux, auxKey }, tx,
                cancellationToken: ct))).ToArray();
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new PlatformLedgerPage(period.ToString("yyyy-MM", CultureInfo.InvariantCulture), accounts, orderedCenters,
            balances, orderedCenters.Select(item => LedgerTotals(item, buckets[item.Key])).ToArray(),
            LedgerTotals(new("", "责任中心合计"), consolidated.Values),
            LedgerTotals(new("", "平台总账"), buckets[null]), differences, entries.Take(pageSize).ToArray(), entries.Length > pageSize,
            auxiliary, auxiliaryReconciled));
    }

    private static PlatformLedgerCenter LedgerTotals(PlatformLedgerOption center, IEnumerable<LedgerBucket> buckets)
    {
        var openingDebit = 0m;
        var openingCredit = 0m;
        var debit = 0m;
        var credit = 0m;
        var closingDebit = 0m;
        var closingCredit = 0m;
        foreach (var row in buckets)
        {
            var closing = row.Opening + row.Debit - row.Credit;
            openingDebit += Math.Max(row.Opening, 0);
            openingCredit += Math.Max(-row.Opening, 0);
            debit += row.Debit;
            credit += row.Credit;
            closingDebit += Math.Max(closing, 0);
            closingCredit += Math.Max(-closing, 0);
        }
        return new(center.Key, center.Label, openingDebit, openingCredit, debit, credit, closingDebit, closingCredit);
    }

    private static async Task<IResult> ReadLedgerVoucherAsync(string? number, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (number is null || number.Length is < 5 or > 40) return Results.NotFound();
        var kind = number[..4];
        long sourceId = 0;
        Guid voucherId = Guid.Empty;
        if (kind == "PGV-")
        {
            if (!Guid.TryParseExact(number[4..], "D", out voucherId)) return Results.NotFound();
            number = "PGV-" + voucherId.ToString("D");
        }
        else if (kind is "PFV-" or "PFE-")
        {
            if (!long.TryParse(number.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out sourceId) || sourceId <= 0)
                return Results.NotFound();
            number = kind + sourceId.ToString(CultureInfo.InvariantCulture);
        }
        else return Results.NotFound();

        var sourceSql = kind switch
        {
            "PGV-" => """
                SELECT COALESCE(v.source_reference,'') Reference,v.summary Description,
                    CASE WHEN coalesce(v.reversed_voucher,v.settles_voucher) IS NOT NULL
                        THEN 'PGV-'||coalesce(v.reversed_voucher,v.settles_voucher) END Related
                FROM platform_finance.gl_voucher v WHERE v.id=@voucherId AND v.state='posted'
                """,
            "PFV-" => """
                SELECT v.reference Reference,
                    CASE WHEN v.kind='receipt' THEN '到账核销' WHEN v.campaign_id IS NOT NULL THEN '集采服务费出账' ELSE '平台收费出账' END
                        || COALESCE(' · 原单红冲：'||r.reason,'') Description,
                    CASE WHEN v.campaign_id IS NOT NULL THEN '集采 #'||v.campaign_id END Related
                FROM platform_finance.fee_voucher v LEFT JOIN platform_finance.bill_reversal r ON r.voucher_id=v.id WHERE v.id=@sourceId
                """,
            _ => """
                SELECT reference Reference,description Description,NULL::text Related
                FROM platform_finance.operating_expense WHERE id=@sourceId
                """
        };
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var args = new { number, voucherId, sourceId };
        var header = await db.QuerySingleOrDefaultAsync<LedgerVoucherHeader>(new CommandDefinition("""
            WITH voucher AS (
                SELECT min(posting_date) Date,min(center_key) Center,min(month_start) SourcePeriod
                FROM platform_finance.gl_source_entry WHERE source_number=@number HAVING count(*)>0
            ), original AS (
            """ + "\n" + sourceSql + "\n" + """
            )
            SELECT v.Date,COALESCE(d.document->>'name', CASE v.Center WHEN 'hq' THEN '总部' WHEN 'unassigned' THEN '未归属' ELSE v.Center END) Center,
                o.Reference,o.Description,v.SourcePeriod,o.Related
            FROM voucher v CROSS JOIN original o LEFT JOIN community.district d ON d.id::text=v.Center
            """, args, tx, cancellationToken: ct));
        if (header is null) return Results.NotFound();
        var lines = (await db.QueryAsync<PlatformLedgerVoucherLine>(new CommandDefinition("""
            SELECT e.account_code Code,COALESCE(a.name,e.account_code) Name,e.debit,e.credit,b.label Bank,e.auxiliary Auxiliary
            FROM platform_finance.gl_source_entry e
            LEFT JOIN platform_finance.gl_account a ON a.code=e.account_code
            LEFT JOIN platform_finance.bank_account b ON b.id=e.bank_account_id
            WHERE e.source_number=@number ORDER BY e.account_code,e.debit DESC,e.credit DESC
            """, args, tx, cancellationToken: ct))).ToArray();
        await tx.CommitAsync(ct);
        return Results.Ok(new PlatformLedgerVoucher(number, header.Date, header.Center, header.Reference, header.Description,
            header.SourcePeriod.ToString("yyyy-MM", CultureInfo.InvariantCulture), header.Related, lines));
    }
}
