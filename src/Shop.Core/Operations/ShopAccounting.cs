using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopAccounting
{
    private const string AccountColumns = "Id,AccountCode,Name,Category,Direction,ParentId,Level,IsLeaf,IsActive,Auxiliary";
    private const string PeriodColumns = "Id,PeriodKey,Year,Month,Status,ClosedOnUtc,ClosedBy,OpeningRevision";
    private const string MappingColumns = "Id,MappingKey,PeriodId,BusinessEvent,DebitAccountCode,CreditAccountCode,TaxAccountCode,Auxiliary,IsActive,Revision";
    private const string OpeningColumns = "AccountId,Debit,Credit,Nullif(AuxiliaryKey,'') AuxiliaryKey,Note";

    internal static async Task<ShopOpeningHome> OpeningHomeAsync(NpgsqlConnection db,CancellationToken ct)
    {
        await using var tx=await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        async Task<string?> Audit(string entity,string action)=>await db.ExecuteScalarAsync<string?>(
            Command("""
                SELECT a.AfterJson::text FROM dbo.DocumentAudit a JOIN dbo.ShopInstance s ON s.Id=1 AND s.ShopInstanceKey=a.EntityId
                WHERE a.EntityType=@entity AND a.Action=@action ORDER BY a.Id DESC LIMIT 1
                """,new{entity,action},tx,ct));
        var options=new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true};
        var applied=await Audit("ShopFinancialOpening","Apply");
        var record=applied is null?null:System.Text.Json.JsonSerializer.Deserialize<ShopOpeningFinancialRecord>(applied,options);
        var saved=await Audit("InventoryOpeningDraft","Save");
        var draft=saved is null?null:System.Text.Json.JsonSerializer.Deserialize<ShopOpeningDraft>(saved,options);
        var period=await db.QuerySingleOrDefaultAsync<ShopAccountingPeriod>(Command(
            "SELECT "+PeriodColumns+" FROM dbo.AccountingPeriod ORDER BY CASE WHEN Status=0 THEN 0 ELSE 1 END,Year DESC,Month DESC LIMIT 1",null,tx,ct));
        var totals=period is null?[]:(await OpeningLinesAsync(db,tx,period.Id,ct));
        var inventory=await Audit("InventoryOpening","Apply");
        decimal? stock=null;
        if(inventory is not null){
            using var json=System.Text.Json.JsonDocument.Parse(inventory);
            if(json.RootElement.TryGetProperty("Result",out var result)&&result.TryGetProperty("TotalCost",out var cost))
                stock=cost.GetDecimal();
        }
        var finance=record?.Detail??draft?.Finance;
        if(stock is null&&draft is not null&&draft.Lines.All(x=>x.Quantity.HasValue&&x.UnitCost.HasValue))
            stock=draft.Lines.Sum(x=>x.Quantity!.Value*x.UnitCost!.Value);
        decimal? Funds(int kind)=>finance is null?null:
            finance.Funds.Where(x=>x.Kind==kind).Any(x=>x.Amount is null)?null:
            finance.Funds.Where(x=>x.Kind==kind).Sum(x=>x.Amount??0);
        decimal? stockDifference=null;
        if(record?.OpeningDate is {} openingDate&&stock is not null){
            var book=await db.QuerySingleOrDefaultAsync<decimal?>(Command("""
                SELECT COALESCE(sum(CASE WHEN a.AccountCode='1405' THEN b.Debit-b.Credit ELSE 0 END),0)
                FROM dbo.AccountingPeriod p LEFT JOIN dbo.OpeningBalance b ON b.PeriodId=p.Id
                LEFT JOIN dbo.Account a ON a.Id=b.AccountId
                WHERE p.Year=@year AND p.Month=@month GROUP BY p.Id
                """,new{year=openingDate.Year,month=openingDate.Month},tx,ct));
            if(book is not null)stockDifference=book-stock;
        }
        var pending=new List<string>();
        if(record?.OpeningDate is null){
            if(draft?.SavedAtUtc is null)pending.Add("尚未保存开账草稿");
            if(finance is null)pending.Add("财务期初资料待填写");
            else{
                if(!finance.OrdersConfirmed)pending.Add("存量订单待核对");
                if(!finance.FundsConfirmed)pending.Add("现金及银行余额待确认");
                if(!finance.BalancesConfirmed)pending.Add("应收应付待确认");
                if(!finance.OtherConfirmed)pending.Add("其他资产负债待确认");
                if(!finance.EquityConfirmed)pending.Add("期初净资产待确认");
            }
            if(draft?.Lines.Any(x=>!x.Confirmed||x.Quantity is null||x.UnitCost is null)==true)
                pending.Add("期初库存数量及成本待确认");
            pending.Add("须完成开账确认后才显示已完成");
        }
        await tx.CommitAsync(ct);
        return new(record?.OpeningDate is not null?"Applied":draft?.SavedAtUtc is not null?"Draft":"NotStarted",
            record?.OpeningDate??draft?.OpeningDate,draft?.SavedAtUtc,period,
            totals.Sum(x=>x.Debit),totals.Sum(x=>x.Credit),Funds(0),Funds(1),
            record?.Summary?.Receivables??finance?.Balances.Where(x=>x.Kind=="Receivable").Sum(x=>x.Amount??0),
            record?.Summary?.Payables??finance?.Balances.Where(x=>x.Kind=="Payable").Sum(x=>x.Amount??0),
            stock,stockDifference,pending.ToArray());
    }
    internal static Task<IEnumerable<ShopAccountingAccount>> AccountsAsync(NpgsqlConnection db, CancellationToken ct) =>
        db.QueryAsync<ShopAccountingAccount>(Command("SELECT " + AccountColumns + " FROM dbo.Account ORDER BY AccountCode", null, null, ct));

    internal static async Task<ShopAccountingAccountNode[]> TreeAsync(NpgsqlConnection db, CancellationToken ct)
    {
        var accounts = (await AccountsAsync(db, ct)).ToLookup(account => account.ParentId);
        return Branch(null);

        ShopAccountingAccountNode[] Branch(long? parentId) => accounts[parentId]
            .Select(account => new ShopAccountingAccountNode(account, Branch(account.Id))).ToArray();
    }

    internal static Task<IEnumerable<ShopAccountingPeriod>> PeriodsAsync(NpgsqlConnection db, CancellationToken ct) =>
        db.QueryAsync<ShopAccountingPeriod>(Command("SELECT " + PeriodColumns + " FROM dbo.AccountingPeriod ORDER BY Year DESC,Month DESC",
            null, null, ct));

    internal static async Task<ShopAccountingPeriod> PeriodAsync(NpgsqlConnection db, int year, int month, CancellationToken ct)
    {
        ValidateMonth(year, month);
        return await FindPeriodAsync(db, year, month, ct)
            ?? throw new ShopOperationException("会计期间不存在。", 404, "period_not_found");
    }

    internal static Task<IEnumerable<ShopAccountMapping>> MappingsAsync(NpgsqlConnection db, int? year, int? month,
        CancellationToken ct)
    {
        if (year.HasValue || month.HasValue)
            ValidateMonth(year.GetValueOrDefault(), month.GetValueOrDefault());

        return db.QueryAsync<ShopAccountMapping>(Command($"""
            SELECT DISTINCT ON (BusinessEvent) {MappingColumns}
            FROM dbo.AccountMapping
            WHERE PeriodId IS NULL OR PeriodId=(SELECT Id FROM dbo.AccountingPeriod WHERE Year=@year AND Month=@month)
            ORDER BY BusinessEvent,PeriodId NULLS LAST
            """, new { year, month }, null, ct));
    }

    internal static async Task<ShopAccountMapping> UpdateMappingAsync(NpgsqlConnection db, Guid actor,
        ShopAccountMappingUpdate request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        var period = await LockOpenPeriodAsync(db, tx, actor, request.Year, request.Month, ct);
        var businessEvent = Required(request.BusinessEvent, 50, "业务来源");
        var debitCode = Required(request.DebitAccountCode, 20, "借方科目");
        var creditCode = Required(request.CreditAccountCode, 20, "贷方科目");
        var taxCode = Clean(request.TaxAccountCode, 20, "税费科目");
        var auxiliary = Clean(request.Auxiliary, 100, "辅助核算");
        var before = await db.QuerySingleOrDefaultAsync<ShopAccountMapping>(Command($"""
            SELECT {MappingColumns} FROM dbo.AccountMapping
            WHERE BusinessEvent=@businessEvent AND (PeriodId=@periodId OR PeriodId IS NULL)
            ORDER BY PeriodId NULLS LAST LIMIT 1
            """, new { businessEvent, periodId = period.Id }, tx, ct))
            ?? throw Invalid("业务来源无效。");
        CheckRevision(before.Revision, request.Revision);

        var codes = new[] { debitCode, creditCode, taxCode }.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var count = await db.ExecuteScalarAsync<int>(Command("""
            SELECT count(*)::int FROM dbo.Account WHERE IsActive AND IsLeaf AND AccountCode=ANY(@codes)
            """, new { codes }, tx, ct));
        if (count != codes.Length)
            throw Invalid("映射科目必须是启用的叶子科目。");

        var after = await db.QuerySingleAsync<ShopAccountMapping>(Command($"""
            INSERT INTO dbo.AccountMapping(PeriodId,BusinessEvent,DebitAccountCode,CreditAccountCode,TaxAccountCode,Auxiliary,IsActive,Revision)
            VALUES(@periodId,@businessEvent,@debitCode,@creditCode,@taxCode,@auxiliary,@IsActive,@revision)
            ON CONFLICT (PeriodId,BusinessEvent) DO UPDATE SET
                DebitAccountCode=EXCLUDED.DebitAccountCode,CreditAccountCode=EXCLUDED.CreditAccountCode,
                TaxAccountCode=EXCLUDED.TaxAccountCode,Auxiliary=EXCLUDED.Auxiliary,
                IsActive=EXCLUDED.IsActive,Revision=EXCLUDED.Revision
            RETURNING {MappingColumns}
            """, new { periodId = period.Id, businessEvent, debitCode, creditCode, taxCode, auxiliary,
                request.IsActive, revision = before.Revision + 1 }, tx, ct));
        await ShopAuditWriter.WriteAsync(db, tx, "AccountMapping", after.MappingKey, "Update", actor, before, after, ct);
        await tx.CommitAsync(ct);
        return after;
    }

    internal static async Task<ShopAccountingOpeningBalances> OpeningBalancesAsync(NpgsqlConnection db, int year,
        int month, CancellationToken ct)
    {
        ValidateMonth(year, month);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var period = await db.QuerySingleOrDefaultAsync<ShopAccountingPeriod>(Command(
            "SELECT " + PeriodColumns + " FROM dbo.AccountingPeriod WHERE Year=@year AND Month=@month",
            new { year, month }, tx, ct));
        var lines = period is null ? [] : await OpeningLinesAsync(db, tx, period.Id, ct);
        await tx.CommitAsync(ct);
        return new(period, lines);
    }

    internal static async Task<ShopAccountingOpeningBalances> ReplaceOpeningAsync(NpgsqlConnection db, Guid actor,
        ShopAccountingOpeningUpdate request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        var period = await LockOpenPeriodAsync(db, tx, actor, request.Year, request.Month, ct);
        CheckRevision(period.OpeningRevision, request.Revision);
        if (request.Lines is null || request.Lines.Length > 5000)
            throw Invalid("请提供期初余额明细，最多 5000 行。");

        var accounts = (await db.QueryAsync<ShopAccountingAccount>(Command("SELECT " + AccountColumns
            + " FROM dbo.Account WHERE IsActive AND IsLeaf AND Id=ANY(@ids)",
            new { ids = request.Lines.OfType<ShopAccountingOpeningLine>().Select(line => line.AccountId).Distinct().ToArray() },
            tx, ct))).ToDictionary(account => account.Id);

        var keys = new HashSet<(long, string?)>();
        var lines = new List<ShopAccountingOpeningLine>(request.Lines.Length);
        foreach (var line in request.Lines)
        {
            if (line is null || !accounts.TryGetValue(line.AccountId, out var account))
                throw Invalid("期初余额只能记入启用的叶子科目。");
            var auxiliary = Clean(line.AuxiliaryKey, 200, "辅助核算键");
            if ((account.Auxiliary is null) != (auxiliary is null))
                throw Invalid("辅助核算键与科目要求不符。");
            if (!keys.Add((line.AccountId, auxiliary)))
                throw Invalid("同一科目和辅助核算键只能录入一次。");
            if (!ValidAmount(line.Debit) || !ValidAmount(line.Credit) || (line.Debit == 0) == (line.Credit == 0))
                throw Invalid("每行须填写一个正数借方或贷方金额，最多四位小数。");
            lines.Add(line with { AuxiliaryKey = auxiliary, Note = Clean(line.Note, 500, "备注") });
        }
        if (lines.Sum(line => line.Debit) != lines.Sum(line => line.Credit))
            throw new ShopOperationException("期初余额借贷合计不平衡。", 409, "opening_unbalanced");

        var periodId = period.Id;
        var before = new ShopAccountingOpeningBalances(period, await OpeningLinesAsync(db, tx, periodId, ct));
        var ordered = OrderLines(lines);
        if (before.Lines.SequenceEqual(ordered))
        {
            await tx.CommitAsync(ct);
            return before;
        }

        await db.ExecuteAsync(Command("DELETE FROM dbo.OpeningBalance WHERE PeriodId=@periodId", new { periodId }, tx, ct));
        await db.ExecuteAsync(Command("""
            INSERT INTO dbo.OpeningBalance(PeriodId,AccountId,Debit,Credit,AuxiliaryKey,Note)
            SELECT @periodId,AccountId,Debit,Credit,COALESCE(AuxiliaryKey,''),Note
            FROM unnest(@ids,@debits,@credits,@auxiliaryKeys,@notes) AS line(AccountId,Debit,Credit,AuxiliaryKey,Note)
            """, new
        {
            periodId,
            ids = ordered.Select(line => line.AccountId).ToArray(),
            debits = ordered.Select(line => line.Debit).ToArray(),
            credits = ordered.Select(line => line.Credit).ToArray(),
            auxiliaryKeys = ordered.Select(line => line.AuxiliaryKey).ToArray(),
            notes = ordered.Select(line => line.Note).ToArray()
        }, tx, ct));
        var updated = await db.QuerySingleAsync<ShopAccountingPeriod>(Command("UPDATE dbo.AccountingPeriod "
            + "SET OpeningRevision=OpeningRevision+1 WHERE Id=@periodId RETURNING " + PeriodColumns,
            new { periodId }, tx, ct));
        var after = new ShopAccountingOpeningBalances(updated, ordered);
        await ShopAuditWriter.WriteAsync(db, tx, "OpeningBalance", period.PeriodKey, "Replace", actor, before, after, ct);
        await tx.CommitAsync(ct);
        return after;
    }

    internal static async Task<ShopAccountingPeriod> LockOpenPeriodAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        Guid actor, int year, int month, CancellationToken ct)
    {
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        ValidateMonth(year, month);
        await RejectClosedDateAsync(db, tx, year, month, ct);
        var args = new { year, month };
        var created = await db.QuerySingleOrDefaultAsync<ShopAccountingPeriod>(Command(
            "INSERT INTO dbo.AccountingPeriod(Year,Month) VALUES(@year,@month) ON CONFLICT(Year,Month) DO NOTHING RETURNING "
            + PeriodColumns, args, tx, ct));
        if (created is not null)
        {
            await ShopAuditWriter.WriteAsync(db, tx, "AccountingPeriod", created.PeriodKey, "Open", actor, null, created, ct);
            return created;
        }

        var period = await db.QuerySingleAsync<ShopAccountingPeriod>(Command("SELECT " + PeriodColumns
            + " FROM dbo.AccountingPeriod WHERE Year=@year AND Month=@month FOR UPDATE", args, tx, ct));
        if (period.Status != 0)
            throw new ShopOperationException("该会计期间已结账。", 409, "period_closed");
        return period;
    }

    internal static async Task RejectClosedDateAsync(NpgsqlConnection db, NpgsqlTransaction? tx, int year, int month,
        CancellationToken ct)
    {
        if (await db.ExecuteScalarAsync<bool>(Command("""
            SELECT EXISTS(SELECT 1 FROM dbo.AccountingPeriod WHERE Status=1 AND (Year,Month)>=(@year,@month))
            """, new { year, month }, tx, ct)))
            throw new ShopOperationException("该会计期间已结账，或位于已结账期间之前。", 409, "period_closed");
    }

    private static Task<ShopAccountingPeriod?> FindPeriodAsync(NpgsqlConnection db, int year, int month, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<ShopAccountingPeriod>(Command("SELECT " + PeriodColumns
            + " FROM dbo.AccountingPeriod WHERE Year=@year AND Month=@month", new { year, month }, null, ct));

    private static async Task<ShopAccountingOpeningLine[]> OpeningLinesAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        long periodId, CancellationToken ct) =>
        OrderLines(await db.QueryAsync<ShopAccountingOpeningLine>(Command("SELECT " + OpeningColumns
            + " FROM dbo.OpeningBalance WHERE PeriodId=@periodId", new { periodId }, tx, ct)));

    private static ShopAccountingOpeningLine[] OrderLines(IEnumerable<ShopAccountingOpeningLine> lines) =>
        lines.OrderBy(line => line.AccountId).ThenBy(line => line.AuxiliaryKey, StringComparer.Ordinal).ToArray();

    private static CommandDefinition Command(string sql, object? args, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);

    private static bool ValidAmount(decimal amount) =>
        amount >= 0 && amount < 100_000_000_000_000m && decimal.Round(amount, 4) == amount;

    private static void ValidateMonth(int year, int month)
    {
        if (year is < 1 or > 9999 || month is < 1 or > 12)
            throw Invalid("请提供有效的自然月。");
    }

    private static void CheckRevision(long actual, long supplied)
    {
        if (actual != supplied)
            throw new ShopOperationException("会计资料已更新，请刷新后重试。", 409, "revision_conflict");
    }

    private static string Required(string? value, int limit, string label) =>
        Clean(value, limit, label) ?? throw Invalid($"请填写{label}。");

    private static string? Clean(string? value, int limit, string label)
    {
        var text = value?.Trim();
        if (text?.Length > limit || text?.Contains('\0') == true)
            throw Invalid($"{label}无效，最多 {limit} 字符。");
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static ShopOperationException Invalid(string message) => new(message, 400);
}
