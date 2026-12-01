using System.Data;
using System.Globalization;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private const string FundsMovement = """
        SELECT source_number Voucher,posting_date Date,center_key Center,bank_account_id BankId,
            account_code Account,sum(debit) Debit,sum(credit) Credit
        FROM platform_finance.gl_source_entry WHERE account_code IN ('1001','1002')
        GROUP BY source_number,posting_date,center_key,bank_account_id,account_code,(debit>0)
        """;
    private sealed record FundsMovementRow(string Voucher, DateOnly Date, string Center, long? BankId,
        string Account, decimal Debit, decimal Credit)
    {
        internal PlatformFundsEntry Entry => new(Voucher, Date, Center, BankId, Debit, Credit);
    }

    private static void MapPlatformFunds(RouteGroupBuilder routes)
    {
        routes.MapGet("/accounting/funds", ReadFundsAsync);
        routes.MapPost("/accounting/funds/import", ImportBankAsync);
        routes.MapPost("/accounting/funds/statements/{id:long}/match", MatchBankAsync);
        routes.MapPost("/accounting/funds/{month}/{bankId:long}/balance", SaveBankBalanceAsync);
        routes.MapPost("/accounting/funds/opening", SaveBankOpeningAsync);
        routes.MapGet("/accounting/outstanding", ReadOutstandingAsync);
        routes.MapGet("/accounting/funds/operations", ReadFundsOperationsAsync);
        routes.MapPost("/accounting/funds/operations", SaveFundsOperationAsync);
    }

    private static async Task<IResult> ReadFundsAsync(string? month, long? bankId, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var args = new { period, next = period.AddMonths(1), bankId };
        CommandDefinition Cmd(string sql) => new(sql, args, tx, cancellationToken: ct);
        var banks = (await db.QueryAsync<PlatformFeeBankAccount>(Cmd("""
            SELECT id,label FROM platform_finance.bank_account WHERE account_set_id=1 ORDER BY district_id NULLS FIRST,label,id
            """))).ToArray();
        if (bankId.HasValue && !banks.Any(account => account.Id == bankId)) return Results.NotFound();
        var opening = (await db.QueryAsync<(string Account, decimal Balance)>(Cmd("""
            SELECT account_code,sum(balance) FROM (
                SELECT account_code,debit-credit balance FROM platform_finance.gl_source_entry
                WHERE posting_date<@period AND account_code IN ('1001','1002')
                UNION ALL
                SELECT account_code,debit-credit FROM platform_finance.gl_opening_entry
                WHERE opening_date<@next AND account_code IN ('1001','1002')
            ) b GROUP BY account_code
            """))).ToDictionary(row => row.Account, row => row.Balance);
        var movements = (await db.QueryAsync<FundsMovementRow>(Cmd("""
            SELECT * FROM (
            """ + "\n" + FundsMovement + "\n" + """
            ) movement WHERE Date>=@period AND Date<@next
            ORDER BY Date,Voucher,Center,BankId,Debit DESC
            """))).ToArray();
        var cash = movements.Where(row => row.Account == "1001").Select(row => row.Entry).ToArray();
        var bank = movements.Where(row => row.Account == "1002").Select(row => row.Entry).ToArray();
        PlatformFundsBalance Total(string code, PlatformFundsEntry[] rows) =>
            new(opening.GetValueOrDefault(code), rows.Sum(row => row.Debit), rows.Sum(row => row.Credit));
        var statements = bankId.HasValue ? (await db.QueryAsync<PlatformBankStatement>(Cmd("""
            SELECT id,bank_id BankId,reference,value_date Date,amount,voucher FROM platform_finance.bank_statement
            WHERE bank_id=@bankId AND value_date>=@period AND value_date<@next ORDER BY value_date,id
            """))).ToArray() : [];
        var balance = bankId.HasValue ? await db.QuerySingleOrDefaultAsync<PlatformBankClosing>(Cmd("""
            SELECT opening,closing FROM platform_finance.bank_statement_balance WHERE bank_id=@bankId AND month_start=@period
            """)) : null;
        var books = await ReadBankBooksAsync(db, tx, period, banks, bank, ct);
        var todos = await ReadFundsTodosAsync(db, tx, period, banks, books, bank, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new PlatformFundsJournal(period.ToString("yyyy-MM", CultureInfo.InvariantCulture), banks,
            Total("1001", cash), Total("1002", bank), cash, bank, bankId, statements, balance, books, todos));
    }

    private static async Task<IResult> ImportBankAsync(PlatformBankImport input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        if (input.BankId <= 0 || input.Csv is not { Length: > 0 and <= 65536 }) return FundsError("请选择银行账户并填写流水。");
        var lines = input.Csv.TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var entries = new Dictionary<string, (DateOnly Date, decimal Amount)>(StringComparer.Ordinal);
        foreach (var line in lines.Skip(lines.FirstOrDefault() == "reference,date,amount" ? 1 : 0))
        {
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length != 3 || fields[0].Length is < 1 or > 180 || fields[0].Any(char.IsControl) ||
                !DateOnly.TryParseExact(fields[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                date.Year < 2000 || date > PlatformFeeReports.Today() ||
                !decimal.TryParse(fields[2], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ||
                amount == 0 || !ValidJournalAmount(Math.Abs(amount)) || !entries.TryAdd(fields[0], (date, amount)))
                return FundsError("每行填唯一流水号、日期（YYYY-MM-DD）与两位小数金额，收入为正，支出为负。");
        }
        if (entries.Count is < 1 or > 500) return FundsError("每批导入 1 至 500 笔流水。");
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (!await LockFundsBankAsync(db, tx, input.BankId, ct)) return Results.NotFound();
        foreach (var (reference, row) in entries)
        {
            var args = new { input.BankId, reference, row.Date, row.Amount, actor };
            var inserted = await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO platform_finance.bank_statement(bank_id,reference,value_date,amount,actor)
                VALUES(@BankId,@reference,@Date,@Amount,@actor) ON CONFLICT(bank_id,reference) DO NOTHING
                """, args, tx, cancellationToken: ct));
            if (inserted == 0 && !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM platform_finance.bank_statement
                    WHERE bank_id=@BankId AND reference=@reference AND value_date=@Date AND amount=@Amount)
                """, args, tx, cancellationToken: ct)))
                return Results.Conflict(new { detail = "流水编号已存在，日期或金额不同，本批未导入。" });
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> MatchBankAsync(long id, PlatformBankMatch input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        var voucher = input.Voucher?.Trim() ?? "";
        if (voucher.Length is < 1 or > 64) return FundsError("请选择已过账凭证。");
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var statement = await db.QuerySingleOrDefaultAsync<PlatformBankStatement>(new CommandDefinition("""
            SELECT id,bank_id BankId,reference,value_date Date,amount,voucher FROM platform_finance.bank_statement
            WHERE id=@id FOR UPDATE
            """, new { id }, tx, cancellationToken: ct));
        if (statement is null) return Results.NotFound();
        if (statement.Voucher is not null)
            return statement.Voucher == voucher ? Results.NoContent() : Results.Conflict(new { detail = "该流水已匹配另一张凭证。" });
        if (!await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM (
            """ + "\n" + FundsMovement + "\n" + """
            ) movement WHERE BankId=@BankId AND Date=@Date AND Account='1002' AND Voucher=@voucher AND Debit-Credit=@Amount)
            """, new { statement.BankId, statement.Date, statement.Amount, voucher }, tx, cancellationToken: ct)))
            return Results.Conflict(new { detail = "凭证的银行账户、日期、收付方向或金额与流水不符。" });
        try
        {
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE platform_finance.bank_statement SET voucher=@voucher,matched_by=@actor,matched_at=now() WHERE id=@id
                """, new { id, voucher, actor }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
        { return Results.Conflict(new { detail = "该凭证银行分录已匹配其他流水。" }); }
    }

    private static async Task<IResult> SaveBankBalanceAsync(string month, long bankId, PlatformBankClosingInput input,
        HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        if (!ValidJournalAmount(Math.Abs(input.Opening)) || !ValidJournalAmount(Math.Abs(input.Closing)))
            return FundsError("请填写两位小数的银行期初和期末余额。");
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        if (!await LockFundsBankAsync(db, tx, bankId, ct)) return Results.NotFound();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.bank_statement_balance(bank_id,month_start,opening,closing,actor)
            VALUES(@bankId,@period,@Opening,@Closing,@actor)
            ON CONFLICT(bank_id,month_start) DO UPDATE SET opening=excluded.opening,closing=excluded.closing,
                actor=excluded.actor,recorded_at=now()
            """, new { bankId, period, input.Opening, input.Closing, actor }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static Task<bool> LockFundsBankAsync(NpgsqlConnection db, NpgsqlTransaction tx, long bankId, CancellationToken ct) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM platform_finance.bank_account WHERE id=@bankId AND account_set_id=1 FOR UPDATE)
            """, new { bankId }, tx, cancellationToken: ct));

    private static IResult FundsError(string message) => Results.BadRequest(new { detail = message });
}
