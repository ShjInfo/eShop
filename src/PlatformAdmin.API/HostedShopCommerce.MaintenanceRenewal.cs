using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record MaintenanceQuoteTerms(DateTime PeriodStart,int ResponseHours,Guid? PreviousOrderKey);

public sealed partial class HostedShopCommerce
{
    private static async Task<MaintenanceQuoteTerms> SaveMaintenanceQuoteTermsAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        OccasionQuoteInput input,SampleDraft draft,CancellationToken ct)
    {
        var start=input.MaintenancePeriodStart!.Value.UtcDateTime;
        var hours=SampleCount(draft,"response_hours");
        long? previousId=null;
        if(input.MaintenancePreviousOrderKey is {} previous)
        {
            var source=await DisputeOrderAsync(db,tx,previous,input.Buyer,ct,lockRow:false);
            var location=CleaningText(input.Location,240);
            var matches=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.OccasionOrder a JOIN dbo.OccasionQuote q ON q.QuoteKey=a.QuoteKey
                    WHERE a.OrderId=@Id AND q.Category='S26' AND q.ParentItemId IS NULL
                        AND q.DraftKey=@DraftKey AND q.Location=@location AND q.DueAt=@start)
                """,new{source.Id,input.DraftKey,location,start},tx,cancellationToken:ct));
            if(source.ConfirmedPaidAmount<=0 || !matches)
                throw OccasionConflict("续单须对应同一客户、同一门店和方案的已付月单，且从原服务月结束时继续。");
            previousId=source.Id;
        }
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.OccasionMaintenanceTerms(QuoteKey,PeriodStart,ResponseHours,PreviousOrderId)
            VALUES(@QuoteKey,@start,@hours,@previousId)
            """,new{input.QuoteKey,start,hours,previousId},tx,cancellationToken:ct));
        return new(start,hours,input.MaintenancePreviousOrderKey);
    }

    private static Task<MaintenanceQuoteTerms?> ReadMaintenanceQuoteTermsAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid key,CancellationToken ct)=>
        db.QuerySingleOrDefaultAsync<MaintenanceQuoteTerms>(new CommandDefinition("""
            SELECT t.PeriodStart,t.ResponseHours,o.ShopOrderKey AS PreviousOrderKey
            FROM dbo.OccasionMaintenanceTerms t LEFT JOIN dbo.ShopOrder o ON o.Id=t.PreviousOrderId
            WHERE t.QuoteKey=@key
            """,new{key},tx,cancellationToken:ct));

    private static async Task RequireMaintenanceRenewalCheckoutAsync(NpgsqlConnection db,NpgsqlTransaction tx,
        Guid previous,Guid buyer,CancellationToken ct)
    {
        // Serialize bookings of different renewal quotes for the same preceding order.
        var original=await DisputeOrderAsync(db,tx,previous,buyer,ct);
        if(await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.OccasionMaintenanceTerms t JOIN dbo.OccasionOrder a ON a.QuoteKey=t.QuoteKey
                JOIN dbo.ShopOrder o ON o.Id=a.OrderId WHERE t.PreviousOrderId=@Id
                AND (o.ConfirmedPaidAmount>0 OR o.OrderStatus=1 AND o.StockPaymentDeadline>clock_timestamp()))
            """,new{original.Id},tx,cancellationToken:ct)))
            throw OccasionConflict("上一服务月已有付款或待付款的续单，请查看原续单。");
    }
}
