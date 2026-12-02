using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using eShop.PlatformBilling;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private sealed record StatementArchive(DateOnly Period, int Version, string Payload);
    private sealed record ArchiveBalance(string AccountCode, decimal Opening, decimal Debit, decimal Credit, decimal Closing);
    private sealed record ArchiveEntry(string SourceKind, string SourceNumber, DateOnly PostingDate, string CenterKey,
        string AccountCode, decimal Debit, decimal Credit, string? Auxiliary);
    private sealed record ArchiveData(ArchiveBalance[] Balances, ArchiveEntry[] Entries);
    private sealed record StatementAmount(string Key, string Label, decimal Amount);
    private sealed record StatementWindow(StatementAmount[][] Tables, ArchiveEntry[] Entries, int Unclassified);
    private static readonly string[] StatementTitles = ["资产负债表", "利润表", "现金流量表", "所有者权益变动表"];
    private static readonly string[] StatementKeys = ["balance", "profit", "cash", "equity"];

    private static async Task<IResult> ReadStatementsAsync(string? month, string? range, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!StatementPeriod(month, range, out var end, out var months)) return FundsError("请选择有效的报告期间。");
        var report = await BuildStatementsAsync(config, end, months, ct);
        return report is null ? Results.Conflict(new { detail = "所选期间尚无连续的已关账归档。" }) : Results.Ok(report);
    }

    private static bool StatementPeriod(string? month, string? range, out DateOnly end, out int months)
    {
        months = range switch { null or "month" => 1, "quarter" => 3, "year" => 12, _ => 0 };
        return PlatformFeeReports.TryMonth(month, out end) && months > 0 && end.Month % months == 0;
    }

    private static async Task<PlatformStatements?> BuildStatementsAsync(IConfiguration config, DateOnly end, int months, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var archives = (await db.QueryAsync<StatementArchive>(new CommandDefinition("""
            SELECT DISTINCT ON (a.period) a.period,a.version,a.payload
            FROM platform_finance.gl_period_archive a JOIN platform_finance.gl_period p ON p.period=a.period
            WHERE p.closed AND a.period BETWEEN @first AND @end ORDER BY a.period,a.version DESC
            """, new { end, first = new DateOnly(end.Year - 1, 1, 1) }, tx, cancellationToken: ct))).ToDictionary(row => row.Period);
        var accounts = (await db.QueryAsync<(string Code, string Name)>(new CommandDefinition(
            "SELECT code,name FROM platform_finance.gl_account", transaction: tx, cancellationToken: ct)))
            .ToDictionary(row => row.Code, row => row.Name);
        var centers = (await db.QueryAsync<(string Key, string Name)>(new CommandDefinition("""
            SELECT 'hq','总部' UNION ALL SELECT 'unassigned','未归属'
            UNION ALL SELECT id::text,COALESCE(document->>'name',id::text) FROM community.district
            """, transaction: tx, cancellationToken: ct))).ToDictionary(row => row.Key, row => row.Name);
        await tx.CommitAsync(ct);
        var used = new SortedDictionary<DateOnly, int>();
        var parsed = new Dictionary<DateOnly, ArchiveData>();
        StatementWindow? Window(DateOnly start, int length)
        {
            var dates = Enumerable.Range(0, length).Select(start.AddMonths).ToArray();
            if (dates.Any(day => !archives.ContainsKey(day))) return null;
            var data = dates.Select(day =>
            {
                used[day] = archives[day].Version;
                if (!parsed.TryGetValue(day, out var source))
                {
                    source = JsonSerializer.Deserialize<ArchiveData>(archives[day].Payload, JournalStorage)
                        ?? throw new InvalidOperationException("财务归档不可读。");
                    parsed.Add(day, source);
                }
                return source;
            }).ToArray();
            return CalculateStatements(data, accounts);
        }
        var start = end.AddMonths(1 - months);
        var current = Window(start, months);
        if (current is null) return null;
        var previous = Window(start.AddMonths(-months), months);
        var priorYear = Window(start.AddYears(-1), months);
        var ytd = Window(new DateOnly(end.Year, 1, 1), end.Month);
        var revision = string.Join(",", used.Select(pair => $"{MonthKey(pair.Key)}v{pair.Value}"));
        var tables = StatementKeys.Select((key, index) =>
        {
            var values = current.Tables[index];
            var earlier = previous?.Tables[index].ToDictionary(row => row.Key);
            var lastYear = priorYear?.Tables[index].ToDictionary(row => row.Key);
            var accumulated = ytd?.Tables[index].ToDictionary(row => row.Key);
            return new PlatformStatementTable(key, StatementTitles[index], values.Select(row => new PlatformStatementRow(
                row.Label, row.Amount, earlier?.GetValueOrDefault(row.Key)?.Amount, lastYear?.GetValueOrDefault(row.Key)?.Amount,
                index == 0 ? null : accumulated?.GetValueOrDefault(row.Key)?.Amount)).ToArray());
        }).ToList();
        var notes = new[]
        {
            "报告范围为平台主体账套，含总部、小区责任中心及未归属分录。金额为人民币。",
            "报表使用已关账归档。损益按业务分录取数，结转和重开反向分录留在账簿。",
            "比较期及累计仅在相应月份都有关账归档时列示。空白代表资料不齐。",
            $"关账归档版本 {revision}。",
            $"现金口径为库存现金及银行存款，同一凭证内的资金互转按净额抵销。待分类现金凭证 {current.Unclassified} 张。",
            "本版按现有平台科目映射列示。对外披露的适用准则及附注由财务确认。"
        };
        tables.Add(new("ledger", "总账发生额明细", current.Entries.OrderBy(row => row.PostingDate).ThenBy(row => row.SourceNumber)
            .Select(row => new PlatformStatementRow($"{row.AccountCode} {accounts.GetValueOrDefault(row.AccountCode)}",
                row.Debit, row.Credit, null, null, row.PostingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                row.SourceNumber, centers.GetValueOrDefault(row.CenterKey, row.CenterKey), row.Auxiliary)).ToArray()));
        var opening = parsed[start].Balances.ToLookup(row => row.AccountCode);
        var closing = parsed[end].Balances.ToLookup(row => row.AccountCode);
        var movements = current.Entries.ToLookup(row => row.AccountCode);
        tables.Add(new("ledger-balance", "科目余额账簿", opening.Select(group => group.Key).Concat(closing.Select(group => group.Key))
            .Distinct().Order(StringComparer.Ordinal).Select(code => new PlatformStatementRow($"{code} {accounts.GetValueOrDefault(code)}",
                opening[code].Sum(row => row.Opening), movements[code].Sum(row => row.Debit),
                movements[code].Sum(row => row.Credit), closing[code].Sum(row => row.Closing))).ToArray()));
        return new PlatformStatements(MonthKey(end), months switch { 3 => "quarter", 12 => "year", _ => "month" }, revision, tables.ToArray(), notes);
    }

    private static StatementWindow CalculateStatements(ArchiveData[] months, Dictionary<string, string> accounts)
    {
        var entries = months.SelectMany(month => month.Entries).ToArray();
        var business = entries.Where(row => row.SourceKind != "period-close").ToArray();
        var first = months[0].Balances.ToLookup(row => row.AccountCode);
        var last = months[^1].Balances.ToLookup(row => row.AccountCode);
        decimal Open(Func<string, bool> selector) => first.Where(row => selector(row.Key)).Sum(row => row.Sum(item => item.Opening));
        decimal Close(Func<string, bool> selector) => last.Where(row => selector(row.Key)).Sum(row => row.Sum(item => item.Closing));
        static bool IsCash(string code) => code is "1001" or "1002";
        static bool IsAsset(string code) => code.StartsWith('1');
        static bool IsDebt(string code) => code.StartsWith('2');
        static bool IsEquity(string code) => code.StartsWith('4');
        var assets = Close(IsAsset);
        var debt = -Close(IsDebt);
        var equity = -Close(IsEquity);
        var profit = business.Where(row => row.AccountCode.StartsWith('6')).Sum(row => row.Credit - row.Debit);
        var fees = business.Where(row => row.AccountCode.StartsWith("6001-", StringComparison.Ordinal)).Sum(row => row.Credit - row.Debit);
        var inflows = new decimal[4];
        var outflows = new decimal[4];
        var unclassified = 0;
        foreach (var voucher in business.GroupBy(row => (row.PostingDate, row.SourceNumber)))
        {
            var cash = voucher.Where(row => IsCash(row.AccountCode)).Sum(row => row.Debit - row.Credit);
            if (cash == 0) continue;
            var groups = voucher.Where(row => !IsCash(row.AccountCode)).Select(row => row.AccountCode switch
            {
                "1601" => 2,
                "2001" or "2501" or "4001" or "4002" => 3,
                "1122" or "1123" or "1221" or "1801" or "2202" or "2203" or "2241" or "2241-01"
                    or "6051" or "6602" => 1,
                _ => 0
            }).Distinct().ToArray();
            var kind = groups.Length == 1 ? groups[0] : 0;
            if (kind == 0) unclassified++;
            inflows[kind] += Math.Max(cash, 0);
            outflows[kind] += Math.Max(-cash, 0);
        }
        var openingCash = Open(IsCash);
        var closingCash = Close(IsCash);
        var openingEquity = -Open(IsEquity);
        var capital = -(Close(code => code is "4001" or "4002") - Open(code => code is "4001" or "4002"));
        var changes = equity - openingEquity - profit - capital;
        var balanceRows = accounts.OrderBy(pair => pair.Key).Where(pair => IsAsset(pair.Key) || IsDebt(pair.Key) || IsEquity(pair.Key))
            .Select(pair => new StatementAmount(pair.Key, $"{pair.Key} {pair.Value}",
                Close(code => code == pair.Key) * (IsAsset(pair.Key) ? 1 : -1))).ToList();
        balanceRows.AddRange([new("assets", "资产合计", assets), new("debt", "负债合计", debt),
            new("equity", "所有者权益合计", equity), new("total", "负债及所有者权益合计", debt + equity),
            new("difference", "资产与负债权益差额", assets - debt - equity)]);
        var profitRows = accounts.OrderBy(pair => pair.Key).Where(pair => pair.Key.StartsWith('6')).Select(pair =>
            new StatementAmount(pair.Key, $"{pair.Key} {pair.Value}", business.Where(row => row.AccountCode == pair.Key)
                .Sum(row => row.Credit - row.Debit))).ToList();
        profitRows.AddRange([new("fees", "平台服务费合计", fees), new("net", "本期损益", profit)]);
        var cashRows = new List<StatementAmount> { new("opening", "期初现金", openingCash) };
        foreach (var (kind, label) in new[] { (1, "经营活动"), (2, "投资活动"), (3, "筹资活动"), (0, "待分类") })
        {
            cashRows.Add(new($"in-{kind}", $"{label}现金流入", inflows[kind]));
            cashRows.Add(new($"out-{kind}", $"{label}现金流出", outflows[kind]));
            cashRows.Add(new($"net-{kind}", $"{label}现金净额", inflows[kind] - outflows[kind]));
        }
        cashRows.AddRange([new("change", "现金净增加额", closingCash - openingCash), new("closing", "期末现金", closingCash),
            new("diff", "与现金账簿差额", closingCash - openingCash - inflows.Sum() + outflows.Sum())]);
        return new StatementWindow([
            balanceRows.ToArray(), profitRows.ToArray(),
            cashRows.ToArray(),
            [new("opening", "期初所有者权益", openingEquity), new("profit", "本期损益", profit),
                new("capital", "实收资本及资本公积变动", capital), new("other", "其他权益变动", changes), new("closing", "期末所有者权益", equity)]
        ], entries, unclassified);
    }

    private static async Task<IResult> ExportStatementsAsync(string? month, string? range, string? revision, string? table, string? format,
        HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!StatementPeriod(month, range, out var end, out var months) || format is not ("pdf" or "xlsx" or "csv"))
            return FundsError("请选择报表期间和导出格式。");
        var report = await BuildStatementsAsync(config, end, months, ct);
        if (report is null || report.Revision != revision) return Results.Conflict(new { detail = "归档版本已变，请刷新报表再下载。" });
        var selected = report.Tables.FirstOrDefault(item => item.Key == table);
        if (selected is null) return Results.NotFound();
        var ledger = selected.Key == "ledger";
        var columns = selected.Key switch
        {
            "ledger" => new[] { "过账日期", "凭证", "科目", "责任中心", "辅助项目", "借方（元）", "贷方（元）" },
            "ledger-balance" => ["科目", "期初净额", "本期借方", "本期贷方", "期末净额"],
            _ => ["项目", "本期", "上期", "上年同期", "本年累计"]
        };
        var rows = selected.Rows.Select(row => ledger ? new object?[] { row.Date, row.Voucher, row.Label, row.Center, row.Auxiliary, row.Amount, row.Previous }
            : [row.Label, row.Amount, row.Previous, row.PriorYear, row.YearToDate]).ToList();
        if (rows.Count > 10000) return Results.Problem("导出超过一万行，请缩小会计期间。", statusCode: 422);
        foreach (var note in format == "pdf" ? [] : report.Notes)
        {
            var row = new object?[columns.Length]; row[0] = note; rows.Add(row);
        }
        var document = new ReportDocument(selected.Title, report.Month, DateTimeOffset.UtcNow, columns, rows.Count, rows, []);
        using var output = new MemoryStream();
        if (format == "csv") await CsvReportWriter.WriteAsync(output, document, ct);
        else if (format == "xlsx") XlsxReportWriter.Write(output, document, ct);
        else PdfReportWriter.Write(output, document, "平台主体账套", ct, scopeLabel: "范围",
            columnWeights: ledger ? [1, 2.6, 1.6, 1.15, 1.1, 0.95, 0.95] : [2.4, 1, 1, 1, 1],
            notes: report.Notes, amountFormat: "#,##0.00");
        return Results.File(output.ToArray(), format switch { "pdf" => "application/pdf",
            "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", _ => "text/csv; charset=utf-8" },
            $"platform-{selected.Key}-{report.Month}.{format}");
    }
}
