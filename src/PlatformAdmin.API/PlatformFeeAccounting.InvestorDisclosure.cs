using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private static DateOnly InvestorMonth(DateOnly day) => new(day.Year, day.Month, 1);

    private static bool TryInvestorScope(string? month, string? scope, out DateOnly period, out CycleFilters filter)
    {
        filter = null!;
        if (!PlatformFeeReports.TryMonth(month, out period)) return false;
        if (scope is null or "month")
        {
            filter = new(period, period.AddMonths(1).AddDays(-1), "all", null, null);
            return true;
        }
        return scope.Length == 21 && scope[10] == '_' &&
            DateOnly.TryParseExact(scope.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) &&
            DateOnly.TryParseExact(scope.AsSpan(11), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) &&
            InvestorMonth(end) == period && TryCycle(start, end, "all", null, null, out filter);
    }

    private static async Task<StatementArchive[]> InvestorArchivesAsync(NpgsqlConnection db, CycleFilters filter,
        NpgsqlTransaction tx, CancellationToken ct) =>
        (await db.QueryAsync<StatementArchive>(new CommandDefinition("""
            SELECT DISTINCT ON (a.period) a.period,a.version,a.payload
            FROM platform_finance.gl_period_archive a JOIN platform_finance.gl_period p ON p.period=a.period
            WHERE p.closed AND a.period BETWEEN @first AND @last ORDER BY a.period,a.version DESC
            """, new { first = InvestorMonth(filter.Start), last = InvestorMonth(filter.End) }, tx, cancellationToken: ct))).ToArray();

    private static string InvestorArchiveKey(StatementArchive[] archives) =>
        string.Join(",", archives.Select(a => $"{MonthKey(a.Period)}v{a.Version}"));

    private static async Task<PlatformInvestorDisclosure?> InvestorDisclosureAsync(NpgsqlConnection db, CycleFilters filter,
        string scope, NpgsqlTransaction tx, CancellationToken ct)
    {
        var payload = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT payload FROM platform_finance.investor_package_disclosure WHERE period=@period AND scope=@scope FOR SHARE
            """, new { period = InvestorMonth(filter.End), scope }, tx, cancellationToken: ct));
        return payload is null ? null : JsonSerializer.Deserialize<PlatformInvestorDisclosure>(payload, JournalStorage);
    }

    private static async Task<(string Archives, PlatformInvestorRow[] Rows, PlatformInvestorDisclosure? Disclosure)?>
        InvestorMetadataAsync(NpgsqlConnection db, CycleFilters filter, string scope, CancellationToken ct)
    {
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var archives = await InvestorArchivesAsync(db, filter, tx, ct);
        var first = InvestorMonth(filter.Start);
        var last = InvestorMonth(filter.End);
        if (archives.Length != (last.Year - first.Year) * 12 + last.Month - first.Month + 1) return null;
        var disclosure = await InvestorDisclosureAsync(db, filter, scope, tx, ct);
        await tx.CommitAsync(ct);

        var entries = archives.SelectMany(archive =>
                (JsonSerializer.Deserialize<ArchiveData>(archive.Payload, JournalStorage)
                    ?? throw new InvalidOperationException("财务归档不可读。")).Entries)
            .Where(row => row.PostingDate >= filter.Start && row.PostingDate <= filter.End &&
                row.SourceKind != "period-close" && row.AccountCode.StartsWith('6'))
            .ToArray();
        var groups = entries.GroupBy(row => row.CenterKey).OrderBy(group => group.Key, StringComparer.Ordinal);
        var rows = new List<PlatformInvestorRow>();
        var district = 0;
        foreach (var group in groups)
        {
            var section = group.Key switch { "hq" => "总部", "unassigned" => "未归属", _ => $"小区 {++district:00}" };
            AddInvestorCenterRows(rows, $"责任中心表现 · {section}", group);
        }
        AddInvestorCenterRows(rows, "责任中心表现 · 平台合计", entries);
        return (InvestorArchiveKey(archives), rows.ToArray(), disclosure);
    }

    private static void AddInvestorCenterRows(List<PlatformInvestorRow> rows, string section, IEnumerable<ArchiveEntry> entries)
    {
        var items = entries.ToArray();
        rows.AddRange([
            new(section, "平台服务费收入", items.Where(row => row.AccountCode.StartsWith("6001-", StringComparison.Ordinal)).Sum(row => row.Credit - row.Debit)),
            new(section, "营业外收入及利得", items.Where(row => row.AccountCode == "6301").Sum(row => row.Credit - row.Debit)),
            new(section, "费用及营业外支出", items.Where(row => row.AccountCode.StartsWith("66", StringComparison.Ordinal) || row.AccountCode == "6711").Sum(row => row.Debit - row.Credit)),
            new(section, "期间损益", items.Sum(row => row.Credit - row.Debit))
        ]);
    }

    private static string InvestorAudit(string? audit) => audit switch
    {
        "unaudited" => "未经审计",
        "reviewed" => "已审阅",
        "audited" => "已审计",
        _ => "审计状态未确认"
    };

    private static string InvestorMatter(PlatformInvestorDisclosure? disclosure)
    {
        if (disclosure is null) return "重大事项尚未配置。";
        var category = disclosure.Matter switch
        {
            "none" => "经核对无重大事项",
            "capital" => "股东出资及权益变动",
            "nonoperating" => "营业外收入及利得",
            "settlement" => "结算调整",
            _ => "其他重大事项"
        };
        if (disclosure.Matter == "none") return $"重大事项 · {category}。";
        var frequency = disclosure.Frequency == "one-off" ? "一次性" : "持续性";
        return $"重大事项 · {category} · {frequency}。";
    }

    private static async Task<IResult> SaveInvestorDisclosureAsync(string? month, string? scope, PlatformInvestorDisclosure input,
        HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is not { } actor ||
            !await repository.IsPlatformAdminAsync(actor, ct)) return Results.Forbid();
        if (!TryInvestorScope(month, scope, out var period, out _) ||
            input.Audit is not ("pending" or "unaudited" or "reviewed" or "audited") ||
            input.Matter is not ("none" or "capital" or "nonoperating" or "settlement" or "other") ||
            (input.Matter == "none"
                ? input.Frequency != "none" || input.ProfitImpact is not null || input.CashImpact is not null
                : input.Frequency is not ("one-off" or "ongoing") || !ValidInvestorImpact(input.ProfitImpact) || !ValidInvestorImpact(input.CashImpact)))
            return FundsError("请选择审计状态和重大事项，并填写适用的利润及现金影响。");
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.investor_package_disclosure(period,scope,payload,actor)
            VALUES(@period,@scope,@payload,@actor)
            ON CONFLICT(period,scope) DO UPDATE SET payload=EXCLUDED.payload, actor=EXCLUDED.actor, changed_at=now()
            """, new { period, scope = scope ?? "month", payload = JsonSerializer.Serialize(input, JournalStorage), actor }, cancellationToken: ct));
        return Results.NoContent();
    }

    private static bool ValidInvestorImpact(decimal? amount) =>
        amount is { } value && value is >= -999999999999m and <= 999999999999m && decimal.Round(value, 2) == value;
}
