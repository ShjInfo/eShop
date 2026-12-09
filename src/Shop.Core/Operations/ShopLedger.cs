using System.Globalization;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopLedger
{
    // An entered opening batch is a complete cutover snapshot. An explicitly cleared batch still resets the baseline.
    private const string Baseline = """
        baseline AS (
            SELECT p.Id,make_date(p.Year,p.Month,1) StartDate FROM dbo.AccountingPeriod p
            WHERE make_date(p.Year,p.Month,1)<=CAST(@from AS date)
              AND (p.OpeningRevision>0 OR EXISTS(SELECT 1 FROM dbo.OpeningBalance b WHERE b.PeriodId=p.Id))
            ORDER BY p.Year DESC,p.Month DESC LIMIT 1
        )
        """;

    internal static async Task<ShopLedgerPage> LedgerAsync(NpgsqlConnection db, long? accountId, DateOnly from, DateOnly to,
        string? auxiliary, int pageIndex, int pageSize, CancellationToken ct, bool exporting = false)
    {
        if (accountId is <= 0 || from>to)
            throw ShopProcurement.Invalid("科目或日期范围无效。");
        if (!exporting)
            CheckPage(pageIndex, pageSize);
        auxiliary = ShopVouchers.Clean(auxiliary, 200);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        if (accountId.HasValue && !await db.ExecuteScalarAsync<bool>(Cmd(
            "SELECT EXISTS(SELECT 1 FROM dbo.Account WHERE Id=@accountId)", new { accountId }, tx, ct)))
            throw new ShopOperationException("会计科目不存在。", 404, "account_not_found");

        var args = new { accountId, from = Iso(from), to = Iso(to), auxiliary, pageSize, skip = (long)pageIndex*pageSize };
        if (await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.AccountingPeriod p WHERE make_date(p.Year,p.Month,1)>CAST(@from AS date)
                AND make_date(p.Year,p.Month,1)<=CAST(@to AS date)
                AND (p.OpeningRevision>0 OR EXISTS(SELECT 1 FROM dbo.OpeningBalance b WHERE b.PeriodId=p.Id)))
            """, args, tx, ct)))
            throw ShopProcurement.Invalid("明细账日期范围跨过期初切换，请按期初日期分段查询。");
        const string scoped = """
            , accounts AS (
                SELECT Id FROM dbo.Account WHERE @accountId IS NULL OR Id=@accountId
                UNION
                SELECT a.Id FROM dbo.Account a JOIN accounts p ON a.ParentId=p.Id
            ), entries AS (
                SELECT v.Id VoucherId,v.VoucherKey,v.VoucherNumber,v.VoucherDate,v.SourceType,v.SourceId,
                    e.LineNo,e.AccountId,a.AccountCode,a.Name AccountName,e.Debit,e.Credit,e.SupplierId,e.CustomerId,
                    e.ProductId,e.WarehouseId,e.AuxiliaryKey,e.Summary
                FROM dbo.Voucher v JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id
                JOIN accounts s ON s.Id=e.AccountId JOIN dbo.Account a ON a.Id=e.AccountId
                WHERE v.Status IN (1,2) AND v.VoucherDate BETWEEN
                    COALESCE((SELECT StartDate FROM baseline),'-infinity'::date) AND CAST(@to AS date)
                  AND (@auxiliary IS NULL OR e.AuxiliaryKey=@auxiliary)
            ), opening AS (
                SELECT COALESCE((SELECT sum(b.Debit-b.Credit) FROM dbo.OpeningBalance b
                    JOIN accounts s ON s.Id=b.AccountId WHERE b.PeriodId=(SELECT Id FROM baseline)
                    AND (@auxiliary IS NULL OR b.AuxiliaryKey=@auxiliary)),0)
                    +COALESCE((SELECT sum(e.Debit-e.Credit) FROM entries e WHERE e.VoucherDate<CAST(@from AS date)),0) Amount
            ), movement AS (SELECT * FROM entries WHERE VoucherDate>=CAST(@from AS date))
            """;
        var sql = "WITH RECURSIVE " + Baseline + scoped;
        var totals = await db.QuerySingleAsync<LedgerTotals>(Cmd(sql + """
             SELECT (SELECT Amount FROM opening) Opening,COALESCE(sum(Debit),0) Debit,
                COALESCE(sum(Credit),0) Credit,count(*) Total FROM movement
            """, args, tx, ct));
        if (exporting)
            ShopReportExport.CheckRowCount(totals.Total);
        var items = await db.QueryAsync<ShopLedgerEntry>(Cmd(sql + """
             SELECT VoucherId,VoucherKey,VoucherNumber,to_char(VoucherDate,'YYYY-MM-DD') VoucherDate,SourceType,SourceId,
                LineNo,AccountId,AccountCode,AccountName,Debit,Credit,
                (SELECT Amount FROM opening)+sum(Debit-Credit) OVER(ORDER BY VoucherDate,VoucherId,LineNo) Balance,
                SupplierId,CustomerId,ProductId,WarehouseId,AuxiliaryKey,Summary
             FROM movement ORDER BY movement.VoucherDate,VoucherId,LineNo LIMIT @pageSize OFFSET @skip
            """, args, tx, ct));
        await tx.CommitAsync(ct);
        return new(args.from, args.to, totals.Opening, totals.Debit, totals.Credit, totals.Opening+totals.Debit-totals.Credit,
            pageIndex, pageSize, totals.Total, items.ToArray());
    }

    internal static async Task<ShopTrialBalance> TrialAsync(NpgsqlConnection db, Month month, int pageIndex, int pageSize,
        CancellationToken ct, NpgsqlTransaction? tx = null, bool exporting = false)
    {
        if (!exporting)
            CheckPage(pageIndex, pageSize);
        var rows = await BalancesAsync(db, month, tx, ct);
        if (exporting)
            ShopReportExport.CheckRowCount(rows.Length);
        var openingDebit = rows.Sum(row => row.OpeningDebit);
        var openingCredit = rows.Sum(row => row.OpeningCredit);
        var debit = rows.Sum(row => row.Debit);
        var credit = rows.Sum(row => row.Credit);
        var closingDebit = rows.Sum(row => row.ClosingDebit);
        var closingCredit = rows.Sum(row => row.ClosingCredit);
        return new(month.Key, openingDebit==openingCredit && debit==credit && closingDebit==closingCredit,
            openingDebit, openingCredit, debit, credit, closingDebit, closingCredit,
            pageIndex, pageSize, rows.Length, Page(rows, pageIndex, pageSize));
    }

    internal static async Task<ShopTrialBalanceRow[]> BalancesAsync(NpgsqlConnection db, Month month,
        NpgsqlTransaction? tx, CancellationToken ct) => (await db.QueryAsync<ShopTrialBalanceRow>(Cmd("WITH " + Baseline + """
        , movements AS (
            SELECT e.AccountId,COALESCE(sum(e.Debit-e.Credit) FILTER(WHERE v.VoucherDate<CAST(@from AS date)),0) Prior,
                COALESCE(sum(e.Debit) FILTER(WHERE v.VoucherDate>=CAST(@from AS date)),0) Debit,
                COALESCE(sum(e.Credit) FILTER(WHERE v.VoucherDate>=CAST(@from AS date)),0) Credit
            FROM dbo.Voucher v JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id
            WHERE v.Status IN (1,2) AND v.VoucherDate BETWEEN
                COALESCE((SELECT StartDate FROM baseline),'-infinity'::date) AND CAST(@to AS date)
            GROUP BY e.AccountId
        ), opening AS (
            SELECT b.AccountId,sum(b.Debit-b.Credit) Amount FROM dbo.OpeningBalance b
            WHERE b.PeriodId=(SELECT Id FROM baseline) GROUP BY b.AccountId
        ), balances AS (
            SELECT a.Id AccountId,a.AccountCode,a.Name,a.Category,a.Direction,
                COALESCE(o.Amount,0)+COALESCE(m.Prior,0) Opening,COALESCE(m.Debit,0) Debit,COALESCE(m.Credit,0) Credit
            FROM dbo.Account a LEFT JOIN movements m ON m.AccountId=a.Id LEFT JOIN opening o ON o.AccountId=a.Id
            WHERE a.IsLeaf OR m.AccountId IS NOT NULL OR o.AccountId IS NOT NULL
        )
        SELECT AccountId,AccountCode,Name,Category,Direction,
            GREATEST(Opening,0) OpeningDebit,GREATEST(-Opening,0) OpeningCredit,Debit,Credit,
            GREATEST(Opening+Debit-Credit,0) ClosingDebit,GREATEST(-Opening-Debit+Credit,0) ClosingCredit
        FROM balances ORDER BY AccountCode
        """, new { from = Iso(month.From), to = Iso(month.To) }, tx, ct))).ToArray();

    internal static async Task<Month> MonthAsync(NpgsqlConnection db, string? value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new(DateTime.UtcNow.Year, DateTime.UtcNow.Month);
        if (DateOnly.TryParseExact(value+"-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new(date.Year, date.Month);
        if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id>0)
            return await db.QuerySingleOrDefaultAsync<Month>(Cmd(
                "SELECT Year,Month MonthNumber FROM dbo.AccountingPeriod WHERE Id=@id", new { id }, null, ct))
                ?? throw new ShopOperationException("会计期间不存在。", 404, "period_not_found");
        throw ShopProcurement.Invalid("期间请使用 YYYY-MM 或期间 ID。");
    }

    internal static void CheckPage(int index, int size)
    {
        if (index<0 || size is <1 or >100)
            throw ShopProcurement.Invalid("分页参数无效。");
    }

    internal static T[] Page<T>(T[] rows, int index, int size) =>
        rows.Skip((int)Math.Min((long)index*size, rows.Length)).Take(size).ToArray();

    internal static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    internal static CommandDefinition Cmd(string sql, object? args, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);

    internal sealed record Month(int Year, int MonthNumber)
    {
        public DateOnly From => new(Year, MonthNumber, 1);
        public DateOnly To => new(Year, MonthNumber, DateTime.DaysInMonth(Year, MonthNumber));
        public string Key => FormattableString.Invariant($"{Year:0000}-{MonthNumber:00}");
    }

    private sealed record LedgerTotals(decimal Opening, decimal Debit, decimal Credit, long Total);
}
