using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private static (int Pieces,decimal Share,decimal Tail) DumplingAllocation(SampleDraft draft)
    {
        var pieces=SampleCount(draft,"pieces_per_portion");
        var total=SamplePrice(draft,"price");
        var share=decimal.Truncate(total*100/pieces)/100;
        if(!ReferralPrice(share)) throw OccasionConflict("逐件实付分摊须至少为一分，请核对每份件数和售价。");
        return (pieces,share,total-share*(pieces-1));
    }

    private static string DumplingTerms(SampleDraft draft)
    {
        var (pieces,share,tail)=DumplingAllocation(draft);
        var allocation=pieces==1?$"实付分摊 ¥{tail:F2}":$"前 {pieces-1} 个各 ¥{share:F2}，第 {pieces} 个 ¥{tail:F2}。部分自取按顺序核销。";
        return $"每份件数：{pieces} 个\n出餐方式：{draft.Fields["serving"]}\n{allocation}";
    }

    private static OccasionLine[] DumplingLines(SampleDraft draft,string terms,Guid owner,DateTime start,DateTime due)
    {
        var (pieces,share,tail)=DumplingAllocation(draft);
        var last=new OccasionLine(Guid.NewGuid(),"DumplingTail",$"第 {pieces} 个\n{terms}",owner,start,due,1,tail,null);
        if(pieces==1) return [last];
        var ordinary=new OccasionLine(Guid.NewGuid(),"DumplingPieces",$"第 1 至 {pieces-1} 个\n{terms}",owner,start,due,pieces-1,share,null);
        return [ordinary,last];
    }

    private async Task ConfirmDumplingPickupAsync(NpgsqlConnection db,NpgsqlTransaction tx,OccasionOrderCore order,
        Guid orderKey,Guid actor,HotDishAction input,HotDishState current,OccasionOrderLine[] lines,DateTime at,CancellationToken ct)
    {
        if(current.OrderedServing!=current.ActualServing) throw OccasionConflict("实际出餐方式与本单约定不符，不能确认自取。");
        if(input.LineKey is not null || input.Pieces is not {} pieces || pieces!=current.OfferedPieces || pieces<1 || current.PickedUpAt is not null)
            throw OccasionConflict("请按出餐登记的实际件数确认，已确认的自取不能重复入账。");
        var remaining=pieces;
        var delivery=new List<ShopSalesDeliveryRequestLine>(lines.Length);
        foreach(var line in lines.OrderBy(line=>line.Kind=="DumplingTail"))
        {
            if(remaining==0) break;
            var units=Math.Min(remaining,line.Units);
            await db.ExecuteAsync(new CommandDefinition("""
                UPDATE dbo.OccasionOrderLine SET ProofKey=gen_random_uuid(),UnitsDelivered=@units,Evidence=@evidence,
                    ReportedBy=@worker,RecordedAt=@at,AcceptedAt=@at WHERE OrderItemId=@OrderItemId
                """,new{units,evidence=$"本批自取 {units} 个，实际{current.ActualServing}。\n{line.CurrentTerms}",
                    worker=line.CurrentWorker,at,line.OrderItemId},tx,cancellationToken:ct));
            delivery.Add(new(line.OrderItemId,units));
            remaining-=units;
        }
        if(remaining!=0) throw OccasionConflict("实际件数超过成交明细。");
        await ShopSales.PostStocklessItemsAsync(db,tx,order.Id,orderKey,delivery.ToArray(),"确认水饺实取件数",false,actor,ct);
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.OccasionHotDish SET PickedUpAt=@at WHERE OrderId=@Id",
            new{at,order.Id},tx,cancellationToken:ct));
        if(pieces<current.DumplingPieces)
            await OpenDisputeCoreAsync(db,tx,orderKey,actor,$"水饺成交 {current.DumplingPieces} 个，实取 {pieces} 个，缺 {current.DumplingPieces-pieces} 个。",ct);
    }
}
