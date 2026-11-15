using System.Data;
using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class ShopDataExportRows
{
    private const string DateFilter = """
        (CAST(@DateFrom AS date) IS NULL OR o.createdonutc >= (CAST(@DateFrom AS date)::timestamp AT TIME ZONE 'Asia/Shanghai'))
        AND (CAST(@DateTo AS date) IS NULL OR o.createdonutc < ((CAST(@DateTo AS date)+1)::timestamp AT TIME ZONE 'Asia/Shanghai'))
        """;

    private const string OrderSql = $"""
        SELECT o.ordernumber,
               to_char(o.createdonutc AT TIME ZONE 'Asia/Shanghai','YYYY-MM-DD HH24:MI:SS'),
               shipping.data->>'Recipient',shipping.data->>'Phone',
               CASE WHEN o.channel='InStore' THEN '门店' WHEN shipping.data->>'Address' IS NOT NULL THEN '配送' END,
               shipping.data->>'Address', items.names, items.quantities, items.prices,
               o.payableamount,o.discountamount,COALESCE(pos.amount,o.confirmedpaidamount),
               o.orderstatus,payment.methods,o.currencycode
        FROM dbo.shoporder o
        CROSS JOIN LATERAL (SELECT o.shippingaddressjson::jsonb data) shipping
        LEFT JOIN LATERAL (
            SELECT json_agg(i.productname ORDER BY i.id)::text names,json_agg(i.quantity ORDER BY i.id)::text quantities,
                   json_agg(i.unitprice ORDER BY i.id)::text prices
            FROM dbo.shoporderitem i WHERE i.shoporderid=o.id
        ) items ON true
        LEFT JOIN dbo.pospayment pos ON pos.shoporderid=o.id
        LEFT JOIN LATERAL (
            SELECT string_agg(method, ' / ' ORDER BY method) methods FROM (
                SELECT m.paymentmethod AS method FROM dbo.paymentallocationmirror m WHERE m.platformshoporderkey=o.platformshoporderkey
                UNION SELECT t.method FROM dbo.pospaymenttender t WHERE t.paymentid=pos.id
            ) methods
        ) payment ON true
        WHERE {DateFilter}
        ORDER BY o.id LIMIT @Limit
        """;

    private const string CustomerSql = $"""
        WITH filtered AS (
            SELECT o.id,o.customerid,o.createdonutc,o.payableamount,o.currencycode,o.shippingaddressjson
            FROM dbo.shoporder o WHERE o.customerid IS NOT NULL AND {DateFilter}
        ), totals AS (
            SELECT customerid,currencycode,sum(payableamount) amount,count(*) count,
                   min(createdonutc) first_at,max(createdonutc) last_at
            FROM filtered GROUP BY customerid,currencycode
        ), summary AS (
            SELECT customerid,string_agg(currencycode || ' ' || amount, ' / ' ORDER BY currencycode) amounts,
                   sum(count) orders,min(first_at) first_at,max(last_at) last_at
            FROM totals GROUP BY customerid
        ), contact AS (
            SELECT DISTINCT ON(customerid) customerid,shippingaddressjson::jsonb AS address
            FROM filtered WHERE shippingaddressjson IS NOT NULL ORDER BY customerid,createdonutc DESC,id DESC
        )
        SELECT c.id,contact.address->>'Recipient',contact.address->>'Phone',
               to_char(s.first_at AT TIME ZONE 'Asia/Shanghai','YYYY-MM-DD HH24:MI:SS'),
               to_char(s.last_at AT TIME ZONE 'Asia/Shanghai','YYYY-MM-DD HH24:MI:SS'),
               COALESCE(s.orders,0)::bigint,s.amounts,contact.address->>'Address'
        FROM dbo.customer c LEFT JOIN summary s ON s.customerid=c.id
        LEFT JOIN contact ON contact.customerid=c.id
        WHERE s.customerid IS NOT NULL OR (CAST(@DateFrom AS date) IS NULL AND CAST(@DateTo AS date) IS NULL)
        ORDER BY c.id LIMIT @Limit
        """;

    internal static async Task<ReportDocument> BuildAsync(NpgsqlConnection db, ShopDataExportTask task, CancellationToken ct)
    {
        var orders = task.Kind == "orders";
        // The hosted shop stores only its checkout address snapshots. It does not expose platform contact details.
        string[] columns = orders
            ? ["订单号","下单时间（北京时间）","顾客姓名","顾客电话","配送方式","配送地址","商品",
                "数量","单价","应付金额","优惠","实付","状态","支付方式","币种","自提码"]
            : ["顾客 ID","姓名","电话","首次下单（北京时间）","最近下单（北京时间）","订单数","累计金额（按币种）",
                "最近本店配送地址","备注"];
        await db.OpenAsync(ct);
        var args = new { task.DateFrom, task.DateTo, Limit = ShopReportExport.MaximumRows + 1 };
        var rows = new List<object?[]>();
        await using var reader = await db.ExecuteReaderAsync(new CommandDefinition(orders ? OrderSql : CustomerSql,
            args, commandTimeout: 120, cancellationToken: ct), CommandBehavior.SequentialAccess);
        while (await reader.ReadAsync(ct))
        {
            ShopReportExport.CheckRowCount(rows.Count + 1);
            var row = new object?[columns.Length];
            for (var i = 0; i < reader.FieldCount; i++)
                row[i] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return new ReportDocument("店铺数据导出", "", DateTimeOffset.UtcNow, columns, rows.Count, rows, []);
    }
}
