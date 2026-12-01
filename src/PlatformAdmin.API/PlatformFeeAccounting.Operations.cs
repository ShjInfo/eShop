using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private sealed record FundsRule(string Debit, string Credit, bool Bank, string? OriginKind, string? TargetAccount, string Caption);
    private static readonly Dictionary<string, FundsRule> FundsRules = new(StringComparer.Ordinal)
    {
        ["advance-receipt"] = new("1002", "2203", true, null, null, "登记预收"),
        ["advance-payment"] = new("1123", "1002", true, null, null, "登记预付"),
        ["merchant-receipt"] = new("1002", "2241-01", true, null, null, "登记商户代收"),
        ["apply-receipt"] = new("2203", "1122", false, "advance-receipt", "1122", "预收抵扣"),
        ["apply-payment"] = new("2202", "1123", false, "advance-payment", "2202", "预付冲抵"),
        ["merchant-settlement"] = new("2241-01", "1002", true, "merchant-receipt", null, "商户代收结算")
    };

    private const string FundsPositions = """
        WITH related AS (
            SELECT COALESCE(op.target_id,v.settles_voucher) target_id,op.origin_id,
                leg.account_code,leg.debit,leg.credit,leg.posting_date
            FROM platform_finance.gl_posted_leg leg
            JOIN platform_finance.gl_voucher posted ON posted.id=leg.id
            JOIN platform_finance.gl_voucher v ON v.id=COALESCE(posted.reversed_voucher,posted.id)
            LEFT JOIN platform_finance.funds_operation op ON op.voucher_id=v.id
            WHERE op.voucher_id IS NOT NULL OR v.settles_voucher IS NOT NULL
        ), positions AS (
            SELECT v.id, COALESCE(op.kind,l.account_code) Kind,v.posting_date Date,
                COALESCE(v.source_reference,v.summary) Reference,l.auxiliary Party,l.debit+l.credit Original,
                CASE WHEN op.kind IS NOT NULL THEN
                    (SELECT COALESCE(sum(CASE WHEN l.account_code='1123' THEN r.credit-r.debit ELSE r.debit-r.credit END),0)
                        FROM related r WHERE r.origin_id=v.id AND r.account_code=l.account_code)
                ELSE
                    (SELECT COALESCE(sum(CASE WHEN l.account_code='1122' THEN r.credit-r.debit ELSE r.debit-r.credit END),0)
                        FROM related r WHERE r.target_id=v.id AND r.account_code=l.account_code)
                END Applied,
                GREATEST(v.posting_date,(SELECT max(r.posting_date) FROM related r
                    WHERE r.origin_id=v.id OR r.target_id=v.id)) Latest
            FROM platform_finance.gl_voucher v
            JOIN platform_finance.gl_posted_leg l ON l.id=v.id
            LEFT JOIN platform_finance.funds_operation op ON op.voucher_id=v.id
            WHERE v.center_key='hq' AND v.reversed_voucher IS NULL AND v.settles_voucher IS NULL
              AND NOT EXISTS (SELECT 1 FROM platform_finance.gl_voucher red WHERE red.reversed_voucher=v.id)
              AND NULLIF(l.auxiliary,'') IS NOT NULL
              AND ((op.kind='advance-receipt' AND l.account_code='2203')
                   OR (op.kind='advance-payment' AND l.account_code='1123')
                   OR (op.kind='merchant-receipt' AND l.account_code='2241-01')
                   OR (op.voucher_id IS NULL AND ((l.account_code='1122' AND l.debit>0) OR (l.account_code='2202' AND l.credit>0))
                       AND (SELECT count(*) FROM platform_finance.gl_posted_leg x
                            WHERE x.id=l.id AND x.account_code=l.account_code)=1))
        )
        """;

    private static async Task<IResult> ReadFundsOperationsAsync(HttpContext http, PlatformAdminRepository repository,
        IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        CommandDefinition Cmd(string sql) => new(sql, transaction: tx, cancellationToken: ct);
        var banks = (await db.QueryAsync<PlatformFeeBankAccount>(Cmd("""
            SELECT id,label FROM platform_finance.bank_account WHERE account_set_id=1 AND district_id IS NULL AND active ORDER BY label,id
            """))).ToArray();
        var positions = (await db.QueryAsync<PlatformFundsDocument>(Cmd(FundsPositions + """
            SELECT id,kind,date,reference,party,original,applied
            FROM positions WHERE kind NOT IN ('1122','2202') OR original>applied ORDER BY date DESC,id
            """))).ToLookup(row => row.Kind is "1122" or "2202");
        var controls = (await db.QueryAsync<PlatformFundsControl>(Cmd("""
            SELECT account_code Account,sum(CASE WHEN account_code='1123' THEN debit-credit ELSE credit-debit END) Balance
            FROM platform_finance.gl_source_entry WHERE account_code IN ('2203','1123','2241-01')
            GROUP BY account_code
            """))).ToArray();
        var activity = (await db.QueryAsync<PlatformFundsActivity>(Cmd("""
            SELECT v.id,op.kind,v.posting_date Date,v.source_reference Reference,
                max(l.auxiliary) Party,sum(l.debit) Amount,
                COALESCE(origin.source_reference,origin.summary) Origin,COALESCE(target.source_reference,target.summary) Target,
                EXISTS(SELECT 1 FROM platform_finance.gl_voucher red WHERE red.reversed_voucher=v.id) Reversed
            FROM platform_finance.funds_operation op
            JOIN platform_finance.gl_voucher v ON v.id=op.voucher_id
            JOIN platform_finance.gl_posted_leg l ON l.id=v.id
            LEFT JOIN platform_finance.gl_voucher origin ON origin.id=op.origin_id
            LEFT JOIN platform_finance.gl_voucher target ON target.id=op.target_id
            GROUP BY v.id,op.kind,origin.id,target.id
            ORDER BY v.posting_date DESC,v.changed_at DESC,v.id LIMIT 100
            """))).ToArray();
        await tx.CommitAsync(ct);
        return Results.Ok(new PlatformFundsOperations(banks, positions[false].ToArray(), positions[true].ToArray(), controls, activity));
    }

    private static async Task<IResult> SaveFundsOperationAsync(PlatformFundsOperationInput input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        var party = input.Party?.Trim() ?? "";
        var reference = input.Reference?.Trim() ?? "";
        if (input.Kind is null || !FundsRules.TryGetValue(input.Kind, out var rule) ||
            party.Length is < 1 or > 180 || reference.Length is < 1 or > 180 || input.Amount <= 0 ||
            !ValidJournalAmount(input.Amount) || rule.Bank != (input.BankId is > 0) ||
            (rule.OriginKind is not null) != (input.Origin is { } origin && origin != Guid.Empty) ||
            (rule.TargetAccount is not null) != (input.Target is { } target && target != Guid.Empty) ||
            input.Origin.HasValue && input.Origin == input.Target)
            return FundsError("请核对往来单位、原单、银行账户及金额。");
        if (rule.OriginKind is null && (input.Origin.HasValue || input.Target.HasValue) ||
            rule.TargetAccount is null && input.Target.HasValue ||
            !rule.Bank && input.BankId.HasValue)
            return FundsError("请按业务类型填写原单及银行账户。");
        var normalized = input with { Party = party, Reference = reference };
        var debit = new PlatformJournalLine(rule.Debit, rule.Debit == "1002" ? null : party,
            rule.Debit == "1002" ? input.BankId : null, input.Amount, 0);
        var credit = new PlatformJournalLine(rule.Credit, rule.Credit == "1002" ? null : party,
            rule.Credit == "1002" ? input.BankId : null, 0, input.Amount);
        return await SaveJournalCoreAsync(new(input.Id, 0, input.PostingDate, rule.Caption, reference,
            [debit, credit], true), actor, null, config, ct, normalized);
    }

    private static async Task<bool> ValidateFundsOperationAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        PlatformFundsOperationInput input, CancellationToken ct)
    {
        if (input.Kind is "merchant-receipt" or "merchant-settlement")
        {
            if (!int.TryParse(input.Party, out var shopId) || shopId <= 0 ||
                shopId.ToString(System.Globalization.CultureInfo.InvariantCulture) != input.Party ||
                !await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.shop WHERE id=@shopId)",
                    new { shopId }, tx, cancellationToken: ct)))
                return false;
        }
        if (input.Origin is not { } origin) return true;
        var rootIds = input.Target is { } target ? new[] { origin, target } : [origin];
        // Lock both source documents in one fixed order before reading any remaining amount.
        var locked = await db.QueryAsync<Guid>(new CommandDefinition("""
            SELECT id FROM platform_finance.gl_voucher WHERE id=ANY(@rootIds) ORDER BY id FOR UPDATE
            """, new { rootIds }, tx, cancellationToken: ct));
        if (locked.Count() != rootIds.Length) return false;
        var rule = FundsRules[input.Kind];
        var available = await db.ExecuteScalarAsync<long>(new CommandDefinition(FundsPositions + """
            SELECT count(*) FROM positions WHERE id=ANY(@rootIds) AND party=@Party
              AND ((id=@Origin AND kind=@OriginKind) OR (id=@Target AND kind=@TargetAccount))
              AND latest<=@PostingDate AND original-applied>=@Amount
            """, new { rootIds, input.Party, input.Origin, input.Target, rule.OriginKind, rule.TargetAccount, input.PostingDate, input.Amount },
            tx, cancellationToken: ct));
        return available == rootIds.Length;
    }

    private static async Task<PlatformBankTodo[]> ReadFundsTodosAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        DateOnly period, PlatformFeeBankAccount[] banks, PlatformBankBooks books, PlatformFundsEntry[] entries, CancellationToken ct)
    {
        var args = new { period, next = period.AddMonths(1) };
        CommandDefinition Cmd(string sql) => new(sql, args, tx, cancellationToken: ct);
        var statements = (await db.QueryAsync<PlatformBankStatement>(Cmd("""
            SELECT id,bank_id BankId,reference,value_date Date,amount,voucher FROM platform_finance.bank_statement
            WHERE value_date>=@period AND value_date<@next
            """))).ToLookup(row => row.BankId);
        var balances = (await db.QueryAsync<(long BankId, decimal Opening, decimal Closing)>(Cmd("""
            SELECT bank_id,opening,closing FROM platform_finance.bank_statement_balance WHERE month_start=@period
            """))).ToDictionary(row => row.BankId);
        var movements = entries.ToLookup(row => row.BankId);
        var todos = new List<PlatformBankTodo>();
        if (books.UnallocatedOpening != 0 || books.Unassigned.Debit != 0 || books.Unassigned.Credit != 0)
            todos.Add(new(null, "未分配银行账户", "有期初余额或银行分录待归属。"));
        foreach (var bank in books.Accounts)
        {
            var label = banks.First(account => account.Id == bank.BankId).Label;
            var bookLegs = movements[bank.BankId].Select(row => (row.Voucher, row.Date, Amount: row.Debit - row.Credit)).ToHashSet();
            var matched = statements[bank.BankId].Where(row => row.Voucher is not null)
                .Select(row => (Voucher: row.Voucher!, row.Date, row.Amount)).ToHashSet();
            var openBank = bookLegs.Except(matched).Count();
            var openStatement = statements[bank.BankId].Count() - matched.Intersect(bookLegs).Count();
            if (openBank != 0 || openStatement != 0)
                todos.Add(new(bank.BankId, label, $"未匹配流水 {openStatement} 笔，未匹配账面发生 {openBank} 笔。"));
            if (balances.TryGetValue(bank.BankId, out var actual))
            {
                var opening = actual.Opening - bank.Balance.Opening;
                var closing = actual.Closing - bank.Balance.Closing;
                if (opening != 0 || closing != 0)
                    todos.Add(new(bank.BankId, label, FormattableString.Invariant($"对账差异，期初 {opening:0.00} 元，期末 {closing:0.00} 元。")));
            }
            else if (bookLegs.Count != 0 || statements[bank.BankId].Any())
                todos.Add(new(bank.BankId, label, "缺少银行对账单期初及期末余额。"));
        }
        return todos.ToArray();
    }
}
