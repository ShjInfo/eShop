using Dapper;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private static async Task<AfterSaleMaintenance?> ReadMaintenanceWorkspaceAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        OccasionOrderCore order,Guid actor,OrderAfterSaleRole role,DateTimeOffset now,decimal paid,CancellationToken ct)
    {
        var merchant=role==OrderAfterSaleRole.Merchant;
        var assigned=merchant && await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionOrderLine WHERE OrderId=@Id AND CurrentWorker=@actor)
            """,new{order.Id,actor},tx,cancellationToken:ct));
        if(merchant && actor!=await CrewOwnerAsync(db,tx,ct)) throw OccasionMissing();
        var terms=await ReadMaintenanceQuoteTermsAsync(db,tx,order.QuoteKey,ct);
        if(terms is null) return null;

        var next=await db.QuerySingleOrDefaultAsync<MaintenanceRenewalRow>(new CommandDefinition("""
            SELECT q.QuoteKey,t.PeriodStart,q.DueAt,t.ResponseHours,q.ApprovedAt,o.ShopOrderKey AS OrderKey,
                coalesce(o.ConfirmedPaidAmount,0) AS Paid
            FROM dbo.OccasionMaintenanceTerms t JOIN dbo.OccasionQuote q ON q.QuoteKey=t.QuoteKey
            LEFT JOIN dbo.OccasionOrder a ON a.QuoteKey=q.QuoteKey
            LEFT JOIN dbo.ShopOrder o ON o.Id=a.OrderId
                AND (o.ConfirmedPaidAmount>0 OR o.OrderStatus=1 AND o.StockPaymentDeadline>clock_timestamp())
            WHERE t.PreviousOrderId=@Id AND q.Buyer=@Buyer AND (o.Id IS NOT NULL OR q.DueAt>@at)
            ORDER BY (o.ConfirmedPaidAmount>0) DESC NULLS LAST, (o.Id IS NOT NULL) DESC,q.ApprovedAt DESC NULLS LAST,q.QuoteKey
            LIMIT 1
            """,new{order.Id,order.Buyer,at=now.UtcDateTime},tx,cancellationToken:ct));
        AfterSaleMaintenanceRenewal? renewal=null;
        if(next is not null)
        {
            var quote=await ReadOccasionQuoteCoreAsync(db,tx,next.QuoteKey,false,ct);
            renewal=new(next.QuoteKey,next.PeriodStart,next.DueAt,quote.Total,next.ResponseHours,next.ApprovedAt,
                next.OrderKey,next.Paid,quote.Lines.Select(line=>new AfterSaleGardenSlot(line.LineKey,line.StartsAt,line.EndsAt,
                    line.UnitPrice*line.Units)).ToArray());
        }

        var faults=Array.Empty<AfterSaleMaintenanceFault>();
        if(!merchant || assigned)
        {
            faults=(await db.QueryAsync<MaintenanceFaultView>(new CommandDefinition("""
                SELECT FaultKey,ReportedBy,Equipment,Description,OpenedAt,DueAt,RespondedBy,RespondedAt,Response,ResponseKind,ScheduledVisitAt,OverdueRecordedAt
                FROM dbo.OccasionMaintenanceFault WHERE OrderId=@Id ORDER BY OpenedAt,FaultKey
                """,new{order.Id},tx,cancellationToken:ct))).Select(row=>MaintenanceFaultAt(row,now)).Select(row=>
                    new AfterSaleMaintenanceFault(row.FaultKey,row.Equipment,row.Description,row.OpenedAt,row.DueAt,row.RespondedAt,
                        row.Response,row.ResponseKind,row.ScheduledVisitAt,row.OverdueRecordedAt,row.Status,row.ElapsedSeconds,row.OverdueSeconds)).ToArray();
        }

        return new(terms.PeriodStart,order.DueAt,terms.ResponseHours,terms.PreviousOrderKey,
            !merchant && paid>0 && order.State=="Open" && terms.PeriodStart<=now.UtcDateTime && now.UtcDateTime<order.DueAt,
            assigned,renewal,faults);
    }

    private sealed record MaintenanceRenewalRow(Guid QuoteKey,DateTime PeriodStart,DateTime DueAt,int ResponseHours,
        DateTime? ApprovedAt,Guid? OrderKey,decimal Paid);
}
