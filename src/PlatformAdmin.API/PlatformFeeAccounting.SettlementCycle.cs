using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.PlatformBilling;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private sealed record CycleFilters(DateOnly Start, DateOnly End, string Kind, int? ShopId, long? Campaign);
    private static bool TryCycle(DateOnly? start, DateOnly? end, string? kind, int? shopId, long? campaign, out CycleFilters filter)
    {
        var last = end ?? PlatformFeeReports.Today();
        var first = start ?? new DateOnly(last.Year, last.Month, 1);
        filter = new(first, last, kind ?? "all", shopId, campaign);
        return first.Year >= 2000 && first <= last && last <= PlatformFeeReports.Today() &&
            last.DayNumber - first.DayNumber <= 365 && shopId is null or > 0 && campaign is null or > 0 &&
            filter.Kind is "all" or "fee" or "held" or "groupbuy";
    }

    private static async Task<IResult> ReadSettlementCycleAsync(DateOnly? start, DateOnly? end, string? kind, int? shopId, long? campaign,
        HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!TryCycle(start, end, kind, shopId, campaign, out var filter)) return FundsError("请选择有效结算周期，最长 366 天。");
        var report = await BuildSettlementCycleAsync(filter, config, ct);
        return report is null ? Results.Problem("明细超过一万条，请缩小周期或选择店铺。", statusCode: 422) : Results.Ok(report);
    }

    private const string CycleSource = """
        WITH fees AS (
            SELECT v.id,v.shop_id,v.campaign_id,v.month_start,v.reference,v.posting_date,v.kind,
                v.transaction_fee+v.tool_fee+v.groupbuy_fee charge,v.cash_amount,
                CASE WHEN v.campaign_id IS NULL THEN 'fee' ELSE 'groupbuy' END category,
                CASE WHEN v.campaign_id IS NULL THEN to_char(v.month_start,'YYYY-MM') ELSE '#'||v.campaign_id END scope
            FROM platform_finance.fee_voucher v
            WHERE v.posting_date<=@End AND (@ShopId::int IS NULL OR v.shop_id=@ShopId)
              AND (@Campaign::bigint IS NULL OR v.campaign_id=@Campaign)
              AND (@Kind='all' OR CASE WHEN v.campaign_id IS NULL THEN 'fee' ELSE 'groupbuy' END=@Kind)
        ), held AS (
            SELECT posted.id,posted.posting_date,leg.auxiliary::int shop_id,op.kind,leg.debit,leg.credit,
                posted.reversed_voucher,posted.source_reference,source.id origin,source.source_reference origin_reference
            FROM platform_finance.gl_posted_leg leg JOIN platform_finance.gl_voucher posted ON posted.id=leg.id
            JOIN platform_finance.funds_operation op ON op.voucher_id=COALESCE(posted.reversed_voucher,posted.id)
            JOIN platform_finance.gl_voucher source ON source.id=COALESCE(op.origin_id,op.voucher_id)
            WHERE leg.account_code='2241-01' AND op.kind IN ('merchant-receipt','merchant-settlement')
              AND posted.posting_date<=@End AND @Kind IN ('all','held') AND @Campaign::bigint IS NULL
              AND (@ShopId::int IS NULL OR leg.auxiliary=@ShopId::text)
        ), events AS (
            SELECT f.category Kind,f.shop_id ShopId,f.scope Scope,f.posting_date Date,f.posting_date PostingDate,
                'PFV-'||f.id Voucher,f.reference Reference,
                CASE f.kind WHEN 'bill' THEN '出账' ELSE '到账核销' END Action,
                f.charge Due,0::numeric Adjustment,f.cash_amount Paid
            FROM fees f
            UNION ALL
            SELECT f.category,f.shop_id,f.scope,(r.recorded_at AT TIME ZONE 'Asia/Shanghai')::date,f.posting_date,
                'PFV-'||f.id,f.reference||' · '||r.reason,'账单红冲',0,-r.transaction_fee-r.tool_fee,0
            FROM fees f JOIN platform_finance.bill_reversal r ON r.voucher_id=f.id
            UNION ALL
            SELECT 'held',h.shop_id,COALESCE(h.origin_reference,'PGV-'||h.origin),h.posting_date,h.posting_date,
                'PGV-'||h.id,COALESCE(h.source_reference,'PGV-'||h.reversed_voucher),
                CASE WHEN h.reversed_voucher IS NOT NULL THEN '代收账务红冲' WHEN h.kind='merchant-receipt' THEN '实际代收' ELSE '实际付商户' END,
                CASE WHEN h.reversed_voucher IS NULL AND h.kind='merchant-receipt' THEN h.credit ELSE 0 END,
                CASE WHEN h.reversed_voucher IS NOT NULL THEN h.credit-h.debit ELSE 0 END,
                CASE WHEN h.reversed_voucher IS NULL AND h.kind='merchant-settlement' THEN h.debit ELSE 0 END
            FROM held h
        )
        """;

    private static async Task<PlatformCycleReport?> BuildSettlementCycleAsync(CycleFilters filter, IConfiguration config, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        CommandDefinition Cmd(string sql) => new(sql, filter, tx, cancellationToken: ct);
        var balances = (await db.QueryAsync<PlatformCycleBalance>(Cmd(CycleSource + """
            , business AS (
                SELECT Kind,ShopId,Scope,
                    COALESCE(sum(Due+Adjustment-Paid) FILTER (WHERE Date<@Start),0) Opening,
                    COALESCE(sum(Due) FILTER (WHERE Date>=@Start),0) Due,
                    COALESCE(sum(Adjustment) FILTER (WHERE Date>=@Start),0) Adjustment,
                    COALESCE(sum(Paid) FILTER (WHERE Date>=@Start),0) Paid,
                    sum(Due+Adjustment-Paid) Closing
                FROM events WHERE Date<=@End GROUP BY Kind,ShopId,Scope
            ), control AS (
                SELECT f.category Kind,f.shop_id ShopId,f.scope Scope,sum(e.debit-e.credit) Ledger
                FROM fees f JOIN platform_finance.gl_source_entry e ON e.source_number='PFV-'||f.id
                WHERE e.account_code='1122' GROUP BY f.category,f.shop_id,f.scope
                UNION ALL
                SELECT 'held',h.shop_id,COALESCE(h.origin_reference,'PGV-'||h.origin),sum(e.credit-e.debit)
                FROM held h JOIN platform_finance.gl_source_entry e ON e.source_number='PGV-'||h.id AND e.account_code='2241-01'
                GROUP BY h.shop_id,COALESCE(h.origin_reference,'PGV-'||h.origin)
            )
            SELECT b.Kind,b.ShopId,s.name Shop,b.Scope,b.Opening,b.Due,b.Adjustment,b.Paid,b.Closing,
                COALESCE(c.Ledger,0) Ledger
            FROM business b JOIN dbo.shop s ON s.id=b.ShopId LEFT JOIN control c USING(Kind,ShopId,Scope)
            WHERE b.Opening<>0 OR b.Due<>0 OR b.Adjustment<>0 OR b.Paid<>0 OR b.Closing<>COALESCE(c.Ledger,0)
            ORDER BY b.Kind,b.ShopId,b.Scope LIMIT 10001
            """))).ToArray();
        var lines = (await db.QueryAsync<PlatformCycleLine>(Cmd(CycleSource + """
            SELECT e.Kind,e.ShopId,s.name Shop,e.Scope,e.Date,e.PostingDate,e.Voucher,e.Reference,e.Action,e.Due,e.Adjustment,e.Paid
            FROM events e JOIN dbo.shop s ON s.id=e.ShopId WHERE e.Date BETWEEN @Start AND @End
            ORDER BY e.Date,e.PostingDate,e.Voucher,e.Action LIMIT 10001
            """))).ToArray();
        const string goodsScope = """
            WITH source AS (
                SELECT s.*, (COALESCE(audit.created_at,c.published_at) AT TIME ZONE 'Asia/Shanghai')::date Settled
                FROM groupbuy.settlement s JOIN groupbuy.campaign c ON c.id=s.campaign_id
                LEFT JOIN LATERAL (SELECT created_at FROM groupbuy.audit WHERE campaign_id=c.id AND from_status=4 AND to_status=5
                    ORDER BY id DESC LIMIT 1) audit ON true
                WHERE @Kind IN ('all','groupbuy') AND c.status IN (5,6)
                  AND (@ShopId::int IS NULL OR s.shop_id=@ShopId) AND (@Campaign::bigint IS NULL OR s.campaign_id=@Campaign)
            )
            """;
        var goods = (await db.QueryAsync<PlatformCycleGoods>(Cmd(goodsScope + """
            SELECT x.campaign_id Campaign,x.shop_id ShopId,s.name Shop,x.Settled,x.order_amount Gross,x.loss_amount Loss,x.paid,
                x.amount Outstanding,x.fee
            FROM source x JOIN dbo.shop s ON s.id=x.shop_id WHERE x.Settled BETWEEN @Start AND @End
            ORDER BY x.Settled,x.campaign_id,x.shop_id LIMIT 10001
            """))).ToArray();
        var goodsPayments = (await db.QueryAsync<PlatformCycleGoodsPayment>(Cmd(goodsScope + """
            SELECT p.campaign_id Campaign,p.shop_id ShopId,p.reference,p.amount FROM source x
            JOIN groupbuy.payment p USING(campaign_id,shop_id)
            WHERE x.Settled BETWEEN @Start AND @End ORDER BY p.campaign_id,p.shop_id,p.reference LIMIT 10001
            """))).ToArray();
        await tx.CommitAsync(ct);
        if (balances.Length > 10000 || lines.Length > 10000 || goods.Length > 10000 || goodsPayments.Length > 10000) return null;
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { filter, balances, lines, goods, goodsPayments }))).ToLowerInvariant();
        return new(filter.Start, filter.End, fingerprint, balances, lines, goods, goodsPayments);
    }

    private static async Task<IResult> ExportSettlementCycleAsync(DateOnly? start, DateOnly? end, string? kind, int? shopId, long? campaign,
        string? version, string? format, string? table, HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!TryCycle(start, end, kind, shopId, campaign, out var filter) || format is not ("pdf" or "xlsx" or "csv") ||
            table is not ("balances" or "lines" or "goods" or "goods-payments"))
            return FundsError("请选择有效周期及导出格式。");
        var report = await BuildSettlementCycleAsync(filter, config, ct);
        if (report is null) return Results.Problem("记录过多，请缩小周期。", statusCode: 422);
        if (report.Version != version) return Results.Conflict(new { detail = "结算资料已变更，请刷新后下载。" });
        var (title, columns, rows) = table switch
        {
            "balances" => ("周期结算汇总", new[] { "业务", "店铺", "来源", "期初未结", "本期应结", "调整", "实际收付", "期末未结", "总账余额", "差异" },
                report.Balances.Select(x => new object?[] { CycleLabel(x.Kind), x.Shop, x.Scope, x.Opening, x.Due, x.Adjustment, x.Paid, x.Closing, x.Ledger, x.Difference })),
            "lines" => ("周期结算凭证明细", new[] { "业务", "店铺", "来源", "业务日", "过账日", "凭证", "原单／流水", "事项", "应结", "调整", "实际收付" },
                report.Lines.Select(x => new object?[] { CycleLabel(x.Kind), x.Shop, x.Scope, $"{x.Date:yyyy-MM-dd}", $"{x.PostingDate:yyyy-MM-dd}", x.Voucher, x.Reference, x.Action, x.Due, x.Adjustment, x.Paid })),
            "goods" => ("集采货款结算来源", new[] { "活动", "店铺", "结算日期", "订单货款", "损耗扣减", "结算时已付", "结算时待付", "平台服务费" },
                report.Goods.Select(x => new object?[] { x.Campaign, x.Shop, $"{x.Settled:yyyy-MM-dd}", x.Gross, x.Loss, x.Paid, x.Outstanding, x.Fee })),
            _ => ("集采货款付款索引", new[] { "活动", "店铺编号", "付款流水", "已付款" },
                report.GoodsPayments.Select(x => new object?[] { x.Campaign, x.ShopId, x.Reference, x.Amount }))
        };
        var actual = rows.ToArray();
        var notes = new[] { "汇总按业务日，差异为期末未结减过账截止日总账余额。账单红冲可影响原过账期间。",
            "商户代收用实收形成应结；集采货款来自业务结算，单独列示。货款付款记录未保存付款日。", $"报告校验码 {version}" };
        if (format != "pdf") actual = [.. actual, .. notes.Select(note => new object?[] { note }.Concat(new object?[columns.Length - 1]).ToArray())];
        var document = new ReportDocument(title, $"{filter.Start:yyyy-MM-dd}_{filter.End:yyyy-MM-dd}", DateTimeOffset.UtcNow,
            columns, actual.Length, actual, []);
        using var output = new MemoryStream();
        if (format == "csv") await CsvReportWriter.WriteAsync(output, document, ct);
        else if (format == "xlsx") XlsxReportWriter.Write(output, document, ct);
        else PdfReportWriter.Write(output, document, "平台主体账套", ct, scopeLabel: "范围",
            columnWeights: columns.Select(column => column is "原单／流水" or "凭证" or "来源" ? 2d : 1d).ToArray(),
            notes: notes, amountFormat: "#,##0.00");
        return Results.File(output.ToArray(), format switch { "pdf" => "application/pdf",
            "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", _ => "text/csv; charset=utf-8" },
            $"platform-settlement-{table}-{filter.Start:yyyyMMdd}-{filter.End:yyyyMMdd}.{format}");
    }

    private static string CycleLabel(string kind) => kind switch
    {
        "fee" => "商户平台收费", "held" => "商户代收待结算", _ => "集采平台服务费"
    };
}
