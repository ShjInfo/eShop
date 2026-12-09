using Npgsql;

namespace eShop.Shop.API;

// Trusted in-process adapter for the S25 rental transaction. No public posting endpoint.
public static class ShopRentalPosting
{
    private static readonly Guid SystemActor = new("833950ce-a82c-43f0-89ad-eab80d95e0b3");

    public static async Task RequireShopAsync(NpgsqlConnection db,NpgsqlTransaction tx,int shopId,CancellationToken ct)
    {
        await using var command=new NpgsqlCommand("SELECT GlobalShopId FROM dbo.ShopInstance WHERE Id=1",db,tx);
        if(await command.ExecuteScalarAsync(ct) is not int actual||actual!=shopId)
            throw new InvalidDataException("租赁订单与总账所属店铺不一致。");
    }

    public static Task ReceiptAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid order,Guid payment,DateOnly date,
        int rent,int deposit,CancellationToken ct) => PostAsync(db,tx,"RentalReceipt",payment,order,date,"租赁收款",
        [("RentalRentReceipt",rent,"预收租金"),("RentalDepositReceipt",deposit,"收到租赁押金")],ct);

    public static Task SettlementAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid order,Guid payment,DateOnly date,
        int rent,int lateFee,int repairFee,CancellationToken ct) => PostAsync(db,tx,"RentalSettlement",order,order,date,
        FormattableString.Invariant($"租赁结算 · 原付款 {payment:D} · 租金 {rent/100m:N2} · 逾期费 {lateFee/100m:N2} · 维修赔偿 {repairFee/100m:N2}"),
        [("RentalEarned",rent,"结转租赁收入"),("RentalLateFee",lateFee,"复核确认的逾期费"),
            ("RentalRepairCompensation",repairFee,"复核确认的维修赔偿")],ct);

    public static Task RefundAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid order,Guid payment,Guid refund,DateOnly date,
        int depositRefund,CancellationToken ct) => PostAsync(db,tx,"RentalRefund",refund,order,date,
        $"押金原路退款到账 · 原付款 {payment:D}",[("RentalDepositRefund",depositRefund,"原路退还押金")],ct);

    private static async Task PostAsync(NpgsqlConnection db,NpgsqlTransaction tx,string type,Guid id,Guid order,DateOnly date,
        string memo,(string Event,int Cents,string Summary)[] amounts,CancellationToken ct)
    {
        if(order==Guid.Empty||id==Guid.Empty||amounts.Any(x=>x.Cents<0))
            throw new InvalidDataException("租赁过账来源或金额无效。");
        var auxiliary=$"rental:{order:D}";
        var legs=amounts.Where(x=>x.Cents>0).SelectMany(x=>new ShopPostingRules.Leg[] {
            new(x.Event+":D",x.Cents/100m,AuxiliaryKey:auxiliary,Summary:x.Summary),
            new(x.Event+":C",-x.Cents/100m,AuxiliaryKey:auxiliary,Summary:x.Summary)
        }).ToArray();
        try { await ShopVouchers.PostBusinessEventAsync(db,tx,SystemActor,type,id,date,legs,$"{memo} · 租赁单 {order:D}",ct,
            useCurrentPeriodForHistoricalReturn:type=="RentalRefund"); }
        catch(ShopOperationException error) { throw new InvalidDataException("租赁凭证过账失败。",error); }
    }
}
