using System.Globalization;
using System.Text.Json;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class PlatformFeeReports
{
    private const decimal ToolPrice = 199m;
    private const decimal TransactionRate = .01m;
    private sealed record District(Guid Id, string Name, string Customers);
    private sealed record Shop(int Id, string Name, Guid? DistrictId, string? DistrictName, bool SelfHosted,
        bool? ToolBillable, string? ToolReference, decimal? NetSales, decimal? TransactionFee, decimal? BilledToolFee,
        string? BillReference, decimal? Receivable, decimal Received, DateOnly? BillDate, long? BillVoucherId);

    internal static void MapPlatformFeeReports(this WebApplication app)
    {
        // Platform finance staff read and post collections; setup, opening and allocation
        // stay with the platform owner. There is no second-person review.
        var routes = app.MapGroup("/api/platform/fee-report").RequireAuthorization("PlatformFinance");
        routes.MapGet("", ReadAsync);
        routes.MapPost("/{month}/{shopId:int}", RecordAsync);
        PlatformFeeAccounting.MapPlatformFeeAccounting(routes);
        app.MapPlatformResponsibilityCenters();
    }

    internal static DateOnly Today() => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date);

    private static DateOnly CurrentMonth()
    {
        var today = Today();
        return new(today.Year, today.Month, 1);
    }

    internal static bool TryMonth(string? value, out DateOnly month)
    {
        month = CurrentMonth();
        return string.IsNullOrWhiteSpace(value) ||
            DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out month)
            && month.Year >= 2000 && month <= CurrentMonth();
    }

    internal static async Task<Guid?> ActorAsync(HttpContext http, PlatformAdminRepository repository, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return Guid.TryParse(http.User.FindFirst("global_person_id")?.Value, out var id)
            && await repository.IsPlatformAdminAsync(id, ct) ? id : null;
    }

    // Platform finance staff use the same ledger but cannot change the account setup,
    // opening balances, bill publication or legacy allocation.
    internal static async Task<Guid?> FinanceActorAsync(HttpContext http, PlatformAdminRepository repository, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.User.IsInRole("Registered") || http.User.IsInRole("Guests")
            || !Guid.TryParse(http.User.FindFirst("global_person_id")?.Value, out var id) || id == Guid.Empty)
            return null;
        if (http.User.IsInRole("PlatformProcurementFinance") && await repository.IsActivePersonAsync(id, ct)) return id;
        return await repository.IsPlatformAdminAsync(id, ct) ? id : null;
    }

    private static async Task<IResult> ReadAsync(string? month, HttpContext http, PlatformAdminRepository repository,
        HostedShopRuntime runtime, IConfiguration config, IHttpClientFactory clients, ILoggerFactory logs, CancellationToken ct)
    {
        if (await FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!TryMonth(month, out var period)) return InvalidMonth();
        var next = period.AddMonths(1);
        var counts = http.User.IsInRole(eShop.ServiceDefaults.SystemAdministrator.Role)
            ? IdentityCustomerDirectory.RegistrationCountAsync(next, http, clients, config, ct)
            : null;
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        District[] districts;
        Shop[] shops;
        using (var rows = await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT id,document->>'name' Name, COALESCE((document->'customers')::text,'[]') Customers
            FROM community.district WHERE COALESCE((document->>'active')::boolean,true);
            """ + ShopSql, new { period, next, shopId = (int?)null }, cancellationToken: ct)))
        {
            districts = (await rows.ReadAsync<District>()).ToArray();
            shops = (await rows.ReadAsync<Shop>()).ToArray();
        }
        var customers = counts is null ? null : await counts;
        if (counts is not null && customers is null) return Results.Problem("注册客户统计暂不可用，请稍后刷新。", statusCode: 503);

        var logger = logs.CreateLogger("PlatformFeeReports");
        var details = new PlatformFeeShop[shops.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, shops.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (i, token) =>
            {
                var shop = shops[i];
                decimal? net = null;
                if (!shop.SelfHosted)
                {
                    try { net = await NetSalesAsync(runtime, shop.Id, period, token); }
                    catch (Exception error) when (!token.IsCancellationRequested && error is
                        (NpgsqlException or TimeoutException or InvalidDataException or ShopRegistrationException))
                    { logger.LogWarning(error, "Fee report could not read shop {ShopId}", shop.Id); }
                }
                var detail = Detail(shop, shop.NetSales ?? net, shop.NetSales.HasValue && net.HasValue && shop.NetSales != net);
                details[i] = detail with { RefundAdjustedCharge = net is { } current && current < shop.NetSales
                    && detail.Received > 0 && detail.ToolFee is { } tool &&
                    decimal.Round(Math.Max(0, current) * TransactionRate, 2, MidpointRounding.AwayFromZero) + tool < detail.Receivable
                    ? decimal.Round(Math.Max(0, current) * TransactionRate, 2, MidpointRounding.AwayFromZero) + tool : null };
            });

        var memberships = districts.SelectMany(d => (JsonSerializer.Deserialize<string[]>(d.Customers) ?? [])
            .Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).Distinct().Select(id => (Person: id, District: d.Id)))
            .ToLookup(pair => pair.Person, pair => pair.District);
        var customerCounts = customers?.People.Select(person => memberships[person].SingleOrDefaultIfUnique())
            .Where(id => id != Guid.Empty).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        if (customers is not null && customerCounts is not null)
            customerCounts[Guid.Empty] = customers.Total - customerCounts.Values.Sum();
        var shopGroups = shops.Zip(details).ToLookup(row => row.First.DistrictId ?? Guid.Empty);
        var names = districts.ToDictionary(d => d.Id, d => d.Name);
        foreach (var group in shopGroups)
            names.TryAdd(group.Key, group.First().First.DistrictName ?? "未归属小区");
        names.TryAdd(Guid.Empty, "未归属小区");
        var summaries = names.OrderBy(p => p.Key == Guid.Empty).ThenBy(p => p.Value, StringComparer.CurrentCulture)
            .Select(p => Summary(p.Key, p.Value, customerCounts?.GetValueOrDefault(p.Key),
                shopGroups[p.Key].Select(row => row.Second).ToArray())).ToArray();
        return Results.Ok(new PlatformFeeReport(period.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            Summary(Guid.Empty, "全平台合计", customers?.Total, details) with { Shops = [] }, summaries));
    }

    private static Guid SingleOrDefaultIfUnique(this IEnumerable<Guid> values)
    {
        using var items = values.GetEnumerator();
        if (!items.MoveNext()) return Guid.Empty;
        var id = items.Current;
        return items.MoveNext() ? Guid.Empty : id;
    }

    private static PlatformFeeSummary Summary(Guid id, string name, int? customers, PlatformFeeShop[] shops) =>
        new(id, name, shops.Length, customers, shops.Sum(s => s.NetSales ?? 0), shops.Sum(s => s.TransactionFee ?? 0),
            shops.Sum(s => s.ToolFee ?? 0), shops.Sum(s => s.Estimated ?? 0), shops.Sum(s => s.Receivable ?? 0),
            shops.Sum(s => s.Received), shops.Sum(s => s.Outstanding ?? 0),
            shops.Count(s => s.NetSales is null), shops.Count(s => s.ToolFee is null),
            shops.Count(s => s.BillingBasisChanged), shops);

    private static PlatformFeeShop Detail(Shop shop, decimal? net, bool billingBasisChanged = false)
    {
        var service = shop.TransactionFee ?? (net.HasValue
            ? decimal.Round(net.Value * TransactionRate, 2, MidpointRounding.AwayFromZero) : (decimal?)null);
        var tool = shop.BilledToolFee ?? (shop.ToolBillable.HasValue ? (shop.ToolBillable.Value ? ToolPrice : 0m) : (decimal?)null);
        var charge = service + tool;
        return new(shop.Id, shop.Name, net, service, tool, shop.BillReference is null ? charge : null,
            shop.Receivable, shop.Received, shop.ToolReference, shop.BillReference, billingBasisChanged, shop.BillDate, shop.BillVoucherId);
    }

    private static async Task<decimal> NetSalesAsync(HostedShopRuntime runtime, int shopId, DateOnly period, CancellationToken ct)
    {
        await using var shopDb = new NpgsqlConnection(await runtime.HistoryConnectionAsync(shopId, ct));
        return await shopDb.ExecuteScalarAsync<decimal>(new CommandDefinition("""
            SELECT COALESCE(sum(e.Credit-e.Debit),0)
            FROM dbo.Voucher v
            LEFT JOIN dbo.Voucher original ON original.Id=v.ReversalOfVoucherId
            JOIN dbo.VoucherEntry e ON e.VoucherId=v.Id
            JOIN dbo.Account a ON a.Id=e.AccountId AND a.Category=4
            WHERE v.Status IN (1,2) AND v.VoucherDate>=@period AND v.VoucherDate<@next
              AND COALESCE(original.SourceType,v.SourceType) IN ('SalesDelivery','SalesReturn')
            """, new { period, next = period.AddMonths(1) }, commandTimeout: 10, cancellationToken: ct));
    }

    private static async Task<IResult> RecordAsync(string month, int shopId, PlatformFeeCommand input, HttpContext http,
        PlatformAdminRepository repository, HostedShopRuntime runtime, IConfiguration config, CancellationToken ct)
    {
        if (await FinanceActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        if (!TryMonth(month, out var period)) return InvalidMonth();
        if (input.Action is not ("tool" or "bill" or "receipt" or "adjust-refund"))
            return Results.BadRequest(new { detail = "请选择有效的收费办理动作。" });
        var reference = input.Reference?.Trim() ?? "";
        var next = period.AddMonths(1);
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        CommandDefinition Cmd(string sql, object parameters) => new(sql, parameters, tx, cancellationToken: ct);
        var locked = await db.ExecuteScalarAsync<int?>(Cmd("SELECT id FROM dbo.shop WHERE id=@shopId FOR UPDATE", new { shopId }));
        if (locked is null) return Results.NotFound();
        var shop = await db.QuerySingleOrDefaultAsync<Shop>(Cmd(ShopSql, new { shopId, period, next }));
        if (shop is null) return Results.NotFound();
        var adjustRefund = input.Action == "adjust-refund";
        var round = 0;
        if (input.Action is "bill" or "adjust-refund")
        {
            round = await db.ExecuteScalarAsync<int>(Cmd("""
                SELECT COALESCE(max(billing_round),0)+1 FROM platform_finance.fee_voucher
                WHERE month_start=@period AND shop_id=@shopId AND kind='bill' AND campaign_id IS NULL
                """, new { period, shopId }));
            if (!adjustRefund && reference.Length == 0)
                reference = round == 1
                    ? FormattableString.Invariant($"PF-{period:yyyyMM}-{shopId}")
                    : FormattableString.Invariant($"PF-{period:yyyyMM}-{shopId}-R{round}");
        }
        if (reference.Length is < 1 or > 200)
            return Results.BadRequest(new { detail = "请填写收费依据或凭据编号。" });

        if (input.Action == "tool")
        {
            if (input.ToolBillable is not { } tool) return Conflict("请选择该店本月是否应收工具费。");
            if (shop.BillReference is not null) return Conflict("该月已出账，工具费依据已锁定。");
            await db.ExecuteAsync(Cmd("""
                WITH saved AS (
                INSERT INTO billing.platform_shop_fee_month(month_start,shop_id,tool_billable,tool_reference,tool_recorded_by)
                VALUES(@period,@shopId,@tool,@reference,@actor)
                ON CONFLICT (month_start,shop_id) DO UPDATE SET tool_billable=EXCLUDED.tool_billable,
                    tool_reference=EXCLUDED.tool_reference,tool_recorded_by=EXCLUDED.tool_recorded_by,tool_recorded_at=now()
                WHERE (platform_shop_fee_month.tool_billable,platform_shop_fee_month.tool_reference)
                    IS DISTINCT FROM (EXCLUDED.tool_billable,EXCLUDED.tool_reference)
                RETURNING month_start,shop_id,tool_billable,tool_reference,tool_recorded_by
                )
                INSERT INTO billing.platform_shop_tool_fee_audit(month_start,shop_id,tool_billable,reference,recorded_by)
                SELECT month_start,shop_id,tool_billable,tool_reference,tool_recorded_by FROM saved
                """, new { period, shopId, tool, reference, actor }));
        }
        else if (input.Action is "bill" or "adjust-refund")
        {
            var reason = input.Reason?.Trim() ?? "";
            if (adjustRefund)
            {
                if (reason.Length is < 2 or > 200 || input.OriginalBillId is not > 0)
                    return Results.BadRequest(new { detail = "请填写原账单和退款调整依据。" });
                if (shop.BillReference == reference && input.Amount == shop.Receivable)
                    return await db.ExecuteScalarAsync<bool>(Cmd("""
                        SELECT EXISTS(SELECT 1 FROM platform_finance.bill_reversal r
                            JOIN platform_finance.fee_voucher old ON old.id=r.voucher_id
                            JOIN platform_finance.fee_voucher replacement ON replacement.id=@replacement
                            WHERE r.voucher_id=@original AND r.reason=@reason
                              AND old.shop_id=replacement.shop_id AND old.month_start=replacement.month_start
                              AND old.billing_round+1=replacement.billing_round)
                        """, new { original = input.OriginalBillId, replacement = shop.BillVoucherId, reason }))
                        ? Results.NoContent() : Conflict("该账单编号已使用，请核对原退款调整。");
                if (shop.BillReference is null || shop.BillVoucherId != input.OriginalBillId || shop.Received <= 0)
                    return Conflict("请刷新并核对有到账记录的当前账单。");
            }
            else if (shop.BillReference is { } existing)
                return shop.BillVoucherId.HasValue && existing == reference && input.Amount == shop.Receivable
                    ? Results.NoContent() : Conflict("已有出账记录，请核对原凭据。");
            if (!shop.ToolBillable.HasValue || shop.SelfHosted) return Conflict("还需核对销售数据和工具费依据。");
            if (!await db.ExecuteScalarAsync<bool>(Cmd(
                "SELECT legal_name IS NOT NULL FROM platform_finance.account_set WHERE id=1", new { })))
                return Conflict("请先在平台财务确认实际签约主体。");
            decimal net;
            try { net = await NetSalesAsync(runtime, shopId, period, ct); }
            catch (Exception error) when (!ct.IsCancellationRequested && error is
                (NpgsqlException or TimeoutException or InvalidDataException or ShopRegistrationException))
            { return Conflict("店铺销售凭证暂无法核对，请稍后重试。"); }
            var detail = Detail(adjustRefund
                ? shop with { BillReference = null, TransactionFee = null }
                : shop, adjustRefund ? Math.Max(0, net) : net);
            if (input.Amount != detail.Estimated) return Conflict("收费金额已变化，请刷新并核对后再登记。");
            if (adjustRefund && (net >= shop.NetSales || detail.Estimated >= shop.Receivable))
                return Conflict("已入账销售净额和应收金额未下降，请核对退款原单。");
            if (await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS(SELECT 1 FROM platform_finance.fee_voucher
                    WHERE month_start=@period AND shop_id=@shopId AND kind='bill' AND campaign_id IS NULL
                      AND reference=@reference)
                """, new { period, shopId, reference })))
                return Conflict("该账单编号已用于本期账单，请使用新编号或留空自动生成。");
            if (adjustRefund)
            {
                var reversed = await db.ExecuteAsync(Cmd("""
                    INSERT INTO platform_finance.bill_reversal(voucher_id,month_start,shop_id,transaction_fee,tool_fee,reason,actor)
                    SELECT id,month_start,shop_id,transaction_fee,tool_fee,@reason,@actor
                    FROM platform_finance.fee_voucher WHERE id=@id AND NOT legacy AND transaction_fee+tool_fee>0
                    ON CONFLICT (voucher_id) DO NOTHING
                    """, new { id = shop.BillVoucherId, reason, actor }));
                if (reversed != 1) return Conflict("原账单无法退款调整，请刷新核对。");
            }
            await db.ExecuteAsync(Cmd("""
                UPDATE billing.platform_shop_fee_month SET net_sales=@net,transaction_fee=@transactionFee,billed_tool_fee=@toolFee,
                    district_id=@districtId,district_name=@districtName,bill_reference=@reference,billed_at=now(),billed_by=@actor
                WHERE month_start=@period AND shop_id=@shopId
                """, new { period, shopId, net, detail.TransactionFee, detail.ToolFee, shop.DistrictId, shop.DistrictName, reference, actor }));
            await db.ExecuteAsync(Cmd("""
                INSERT INTO platform_finance.fee_voucher(month_start,shop_id,kind,reference,posting_date,transaction_fee,tool_fee,actor,billing_round)
                VALUES(@period,@shopId,'bill',@reference,@postingDate,@transactionFee,@toolFee,@actor,@round)
                """, new { period, shopId, reference, postingDate = Today(), detail.TransactionFee, detail.ToolFee, actor, round }));
        }
        else
        {
            if (shop.BillDate is not { } billDate || input.Amount is not { } amount ||
                input.ReceiptDate is not { } date || input.BankAccountId is not { } bank)
                return Conflict("请核对已出账账单、到账账户、金额和实际到账日期。");
            var error = await PlatformFeeAccounting.PostReceiptAsync(db, tx, actor,
                new(period, shopId, null, billDate, shop.Receivable.GetValueOrDefault() - shop.Received),
                new(reference, amount, date, bank), ct);
            if (error is not null) return Conflict(error);
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal static IResult InvalidMonth() => Results.BadRequest(new { detail = "请选择有效月份，最晚可查本月。" });
    private static IResult Conflict(string message) => Results.Conflict(new { detail = message });

    private const string ShopSql = """
        SELECT s.id,s.name,
            CASE WHEN f.billed_at IS NOT NULL THEN f.district_id ELSE d.id END DistrictId,
            CASE WHEN f.billed_at IS NOT NULL THEN f.district_name ELSE d.name END DistrictName,
            COALESCE(a.hostingmode='self',false) SelfHosted, f.tool_billable ToolBillable,f.tool_reference ToolReference,
            f.net_sales NetSales,f.transaction_fee TransactionFee,f.billed_tool_fee BilledToolFee,f.bill_reference BillReference,
            CASE WHEN ledger.BillVoucherId IS NOT NULL THEN ledger.Receivable END Receivable,
            COALESCE(ledger.Received,0) Received,ledger.BillDate,ledger.BillVoucherId
        FROM dbo.shop s
        LEFT JOIN LATERAL (
            SELECT status,hostingmode,reviewedonutc FROM dbo.shopapplication
            WHERE shopid=s.id ORDER BY createdonutc DESC,id DESC LIMIT 1
        ) a ON true
        LEFT JOIN LATERAL (
            SELECT (array_agg(id))[1] id,(array_agg(document->>'name'))[1] name
            FROM community.district WHERE document->'shops' @> jsonb_build_array(s.id)
                AND COALESCE((document->>'active')::boolean,true)
            HAVING count(*)=1
        ) d ON true
        LEFT JOIN billing.platform_shop_fee_month f ON f.shop_id=s.id AND f.month_start=@period
        LEFT JOIN platform_finance.fee_balance ledger ON ledger.shop_id=s.id AND ledger.month_start=@period
        WHERE (CAST(@shopId AS integer) IS NULL OR s.id=@shopId) AND (f.billed_at IS NOT NULL OR (
            (a.status IS NULL OR a.status=2)
            AND (a.hostingmode='self' OR s.databaseprovisioningstatus=2 OR s.databaseprovisionedonutc IS NOT NULL)
            AND COALESCE(GREATEST(s.databaseprovisionedonutc,a.reviewedonutc),'-infinity'::timestamptz)
                < CAST(@next AS timestamp) AT TIME ZONE 'Asia/Shanghai'))
        ORDER BY s.name,s.id;
        """;
}
