using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using Dapper;
using eShop.PlatformBilling;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private static async Task<IResult> InvestorPackageAsync(string? month, string? scope, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!TryInvestorScope(month, scope, out var period, out var filter)) return FundsError("请选择会计月份。");
        var package = await BuildInvestorPackageAsync(period, filter, scope ?? "month", config, ct);
        return package is null ? Results.Conflict(new { detail = "请先关账并确认本期结算数据可读取。" }) : Results.Ok(package);
    }

    private static async Task<PlatformInvestorPackage?> BuildInvestorPackageAsync(DateOnly period, CycleFilters filter, string scope, IConfiguration config, CancellationToken ct)
    {
        var statements = await BuildStatementsAsync(config, period, 1, ct);
        if (statements is null) return null;
        var end = filter.End;
        var cycle = await BuildSettlementCycleAsync(filter, config, ct);
        if (cycle is null) return null;
        var outstanding = await BuildOutstandingAsync(end, config, ct);
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        var metadata = await InvestorMetadataAsync(db, filter, scope, ct);
        if (metadata is null) return null;
        var trade = await db.QuerySingleAsync<(decimal Amount, int Shops)>(new CommandDefinition("""
            SELECT COALESCE(sum(net_sales),0), count(*)::int
            FROM billing.platform_shop_fee_month
            WHERE month_start=@period AND billed_at IS NOT NULL AND net_sales IS NOT NULL
            """, new { period }, cancellationToken: ct));
        var verifiedStatements = await BuildStatementsAsync(config, period, 1, ct);
        if (verifiedStatements?.Revision != statements.Revision) return null;

        var rows = new List<PlatformInvestorRow>();
        foreach (var table in statements.Tables.Where(table => StatementKeys.Contains(table.Key)))
        {
            foreach (var row in table.Rows)
            {
                var code = row.Label.Split(' ', 2);
                var label = code.Length == 2 && code[0].All(c => char.IsAsciiDigit(c) || c == '-')
                    ? InvestorAccountLabel(code[0]) : row.Label;
                rows.Add(new(table.Title, label, row.Amount, row.Previous, row.PriorYear, row.YearToDate));
            }
        }

        foreach (var (kind, section) in new[]
        {
            ("fee", "商户平台收费"), ("groupbuy", "集采平台服务费"), ("held", "商户代收待结算")
        })
        {
            var group = cycle.Balances.Where(row => row.Kind == kind).ToArray();
            rows.AddRange([
                new(section, "期初未结", group.Sum(item => item.Opening)),
                new(section, "本期应结", group.Sum(item => item.Due)),
                new(section, "调整", group.Sum(item => item.Adjustment)),
                new(section, "实际收付", group.Sum(item => item.Paid)),
                new(section, "期末未结", group.Sum(item => item.Closing)),
                new(section, "截止日总账余额", group.Sum(item => item.Ledger)),
                new(section, "逐项差异绝对值合计", group.Sum(item => Math.Abs(item.Difference)))
            ]);
        }
        rows.AddRange([
            new("交易额", "已出账店铺净销售额", scope != "month" || trade.Shops == 0 ? null : trade.Amount),
            new("交易额", "已计入店铺数", scope == "month" ? trade.Shops : null),
            new("集采货款", "结算订单货款", cycle.Goods.Sum(item => item.Gross)),
            new("集采货款", "损耗扣减", cycle.Goods.Sum(item => item.Loss)),
            new("集采货款", "结算时已付", cycle.Goods.Sum(item => item.Paid)),
            new("集采货款", "结算时待付", cycle.Goods.Sum(item => item.Outstanding))
        ]);
        foreach (var (account, section, ledger) in new[]
        {
            ("1122", "应收账款账龄", outstanding.Receivable), ("2202", "应付账款账龄", outstanding.Payable)
        })
        {
            var buckets = outstanding.Items.Where(row => row.Account == account).ToLookup(row => InvestorAge(row, end));
            string[] labels = ["0–30 天", "31–60 天", "61–90 天", "91 天及以上", "无原单日期", "反向余额"];
            rows.AddRange(labels.Select((label, index) => new PlatformInvestorRow(section, label, buckets[index].Sum(row => row.Balance))));
            var balance = buckets.SelectMany(group => group).Sum(row => row.Balance);
            rows.AddRange([new(section, "明细余额", balance), new(section, "总账余额", ledger), new(section, "差异", balance - ledger)]);
        }
        rows.AddRange(metadata.Value.Rows);
        var disclosure = metadata.Value.Disclosure;
        if (disclosure is { Matter: not "none" })
            rows.AddRange([new("重大事项", "当期利润影响", disclosure.ProfitImpact),
                new("重大事项", "当期现金流影响", disclosure.CashImpact)]);
        string[] notes = [
             $"内部预览 · {InvestorAudit(disclosure?.Audit)} · 人民币。",
            $"结算统计 {filter.Start:yyyy-MM-dd} 至 {filter.End:yyyy-MM-dd}。四张财务报表采用 {MonthKey(period)} 会计月口径；账龄采用结算截止日。",
            $"会计归档版本 {statements.Revision}。比较期空白表示归档资料不足。",
            "收费与代收按业务日汇总，总账按过账日核对。集采货款来自活动结算快照。",
            "集采订单货款为结算范围内的业务金额。平台服务费收入以利润表为准。",
            "月度交易额覆盖已出账且已有净销售额快照的店铺；独立周期不按天分摊月度交易额。",
            InvestorMatter(disclosure),
            "账户和业务数据仅以固定科目名称及汇总值列示。"
        ];
        var month = MonthKey(period);
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { month, scope, rows, notes, disclosure, metadata.Value.Archives }))).ToLowerInvariant();
        var archive = statements.Revision.Split(',').Single(value => value.StartsWith(month + "v", StringComparison.Ordinal));
        if (!metadata.Value.Archives.Split(',').Contains(archive, StringComparer.Ordinal)) return null;
        return new(month, version, int.Parse(archive.AsSpan(8), CultureInfo.InvariantCulture), rows.ToArray(), notes, scope, disclosure, metadata.Value.Archives);
    }

    private static int InvestorAge(PlatformOutstandingItem row, DateOnly end)
    {
        if (row.Balance < 0) return 5;
        if (row.Opened is not { } opened) return 4;
        return (end.DayNumber - opened.DayNumber) switch { <= 30 => 0, <= 60 => 1, <= 90 => 2, _ => 3 };
    }

    private static string InvestorAccountLabel(string code) => code switch
    {
        "6001-01" => "交易服务费",
        "6001-02" => "工具费",
        "6001-03" => "集采服务费",
        "6051" => "其他业务收入",
        "6117" => "其他收益",
        "6301" => "营业外收入及利得",
        "6602" => "管理费用",
        "6603" => "财务费用",
        "6711" => "营业外支出",
        "1001" => "库存现金",
        "1002" => "银行存款",
        "1122" => "应收账款",
        "2202" => "应付账款",
        "2241-01" => "商户代收待结算款",
        _ => $"会计科目 {code}"
    };

    private static async Task<IResult> InvestorReleasesAsync(string? month, string? scope, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!TryInvestorScope(month, scope, out var period, out var filter)) return FundsError("请选择会计月份。");
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        var releases = await db.QueryAsync<(string Version, DateTime ReleasedAt)>(new CommandDefinition("""
            SELECT version,released_at AS ReleasedAt FROM platform_finance.investor_package_release
            WHERE period=@period AND scope=@scope ORDER BY released_at DESC,version
            """, new { period, scope = scope ?? "month" }, cancellationToken: ct));
        return Results.Ok(releases.Select(row => new PlatformInvestorRelease(row.Version, row.ReleasedAt)));
    }

    private static async Task<IResult> ApproveInvestorPackageAsync(string? month, string? scope, PlatformInvestorApproval input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is not { } actor ||
            !await repository.IsPlatformAdminAsync(actor, ct)) return Results.Forbid();
        if (!input.Confirmed || !TryInvestorScope(month, scope, out var period, out var filter)) return FundsError("请先确认核对事项。");
        var report = await BuildInvestorPackageAsync(period, filter, scope ?? "month", config, ct);
        if (report is null || report.Version != input.Version)
            return Results.Conflict(new { detail = "资料包版本已变，请重新核对。" });
        if (report.Disclosure is null || report.Disclosure.Audit == "pending")
            return Results.Conflict(new { detail = "请先确认审计状态和重大事项配置。" });
        if (report.Rows.Any(row => row.Label.Contains("差", StringComparison.Ordinal) && row.Current is not (null or 0m)))
            return Results.Conflict(new { detail = "资料包存在对账差异，请核对后再批准。" });
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var months = await db.QueryAsync<DateOnly>(new CommandDefinition("""
            SELECT period FROM platform_finance.gl_period WHERE period BETWEEN @first AND @period
            ORDER BY period FOR UPDATE
            """, new { first = InvestorMonth(filter.Start), period }, tx, cancellationToken: ct));
        var currentArchives = await InvestorArchivesAsync(db, filter, tx, ct);
        var currentDisclosure = await InvestorDisclosureAsync(db, filter, scope ?? "month", tx, ct);
        if (months.Count() != currentArchives.Length || InvestorArchiveKey(currentArchives) != report.ScopeArchives ||
            currentDisclosure != report.Disclosure)
            return Results.Conflict(new { detail = "会计归档或披露配置已变，请重新核对。" });
        var payload = JsonSerializer.Serialize(report, JournalStorage);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO platform_finance.investor_package_release(period,version,archive_version,actor,payload,scope)
            VALUES(@period,@Version,@ArchiveVersion,@actor,@payload,@Scope)
            ON CONFLICT(period,version) DO NOTHING
            """, new { period, report.Version, report.ArchiveVersion, actor, payload, report.Scope }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ExportInvestorPackageAsync(string? month, string? scope, string? version, string? format, bool? released,
        HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!TryInvestorScope(month, scope, out var period, out var filter) || format is not ("pdf" or "xlsx"))
            return FundsError("请选择会计月份和导出格式。");
        PlatformInvestorPackage? report;
        var generated = DateTimeOffset.UtcNow;
        if (released == true)
        {
            await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
            var saved = await db.QuerySingleOrDefaultAsync<(string? Payload, DateTime ReleasedAt)>(new CommandDefinition("""
                SELECT payload,released_at FROM platform_finance.investor_package_release WHERE period=@period AND version=@version AND scope=@scope
                """, new { period, version, scope = scope ?? "month" }, cancellationToken: ct));
            if (saved.Payload is null) return Results.NotFound();
            report = JsonSerializer.Deserialize<PlatformInvestorPackage>(saved.Payload, JournalStorage);
            generated = saved.ReleasedAt;
        }
        else report = await BuildInvestorPackageAsync(period, filter, scope ?? "month", config, ct);
        if (report is null || report.Version != version)
            return Results.Conflict(new { detail = "资料包已失效，请刷新后重新核对。" });

        string[] columns = ["报表", "项目", "本期", "上期", "上年同期", "本年累计"];
        var rows = report.Rows.Select(row => new object?[] { row.Section, row.Label, row.Current, row.Previous, row.PriorYear, row.YearToDate }).ToList();
        var status = (released == true ? "已批准" : "内部预览") + " · " + InvestorAudit(report.Disclosure?.Audit ?? (released == true ? "unaudited" : "pending"));
        var title = $"投资人资料包（{status}）";
        var notes = report.Notes.Skip(1).Prepend($"{status} · 人民币 · 版本 {report.Version[..12]}").ToArray();
        if (format == "xlsx")
            rows.AddRange(notes.Select(note => new object?[] { note, null, null, null, null, null }));
        var periodLabel = report.Scope == "month" ? report.Month : report.Scope.Replace("_", " 至 ", StringComparison.Ordinal);
        var document = new ReportDocument(title, periodLabel, generated,
            columns, rows.Count, rows, []);
        using var output = new MemoryStream();
        if (format == "xlsx") XlsxReportWriter.Write(output, document, ct);
        else PdfReportWriter.Write(output, document, "平台主体账套", ct, scopeLabel: "范围",
            columnWeights: [1.4, 2, 1, 1, 1, 1], notes: notes, amountFormat: "#,##0.00");
        return Results.File(output.ToArray(), format == "pdf" ? "application/pdf" :
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"investor-{(released == true ? "approved" : "preview")}-{report.Month}-{report.Version[..12]}.{format}");
    }
}
