extern alias RentalAccounting;

using Npgsql;
using Posting = RentalAccounting::eShop.Shop.API.ShopRentalPosting;

namespace eShop.WebApp.Services.Commerce;

internal static class RentalAccounting
{
    internal static async Task PostAsync(NpgsqlConnection db,NpgsqlTransaction tx,RentalSimulationOrder order,CancellationToken ct)
    {
        await Posting.RequireShopAsync(db,tx,order.ShopId,ct);
        if(order.SandboxPayment is not {PaymentId:{} payment,PaidAt:{} paid,EventId:not null})return;

        var rent=order.Agreement.RentCents;
        var deposit=order.Agreement.DepositCents;
        await Posting.ReceiptAsync(db,tx,order.Key,payment,Date(paid),rent,deposit,ct);
        if(order.SandboxRefund is not {} refund)return;

        var approval=order.Receipts.Single(x=>x.Type=="原路退款申请");
        var returned=order.Receipts.Any(x=>x.Type=="归还验收");
        var reviewed=order.Receipts.SingleOrDefault(x=>x.Type=="团长独立复核通过");
        if(order.ReturnChecklist?.Id!=refund.ReturnKey||refund.PaymentId!=payment||approval.AmountCents!=refund.AmountCents||
            refund is not {LateFeeCents:{} late,RepairFeeCents:{} repair}||late<0||repair<0||
            deposit!=checked(refund.AmountCents+late+repair)||
            (reviewed is null?(!returned||late!=0||repair!=0):reviewed.AmountCents!=late+repair))
            throw new InvalidDataException("退押金过账缺少对应的验收或复核，或金额分项与原付款不一致。");

        await Posting.SettlementAsync(db,tx,order.Key,payment,Date(approval.RecordedAt),rent,late,repair,ct);
        if(refund.EventId is null)return;
        var settled=order.Receipts.Single(x=>x.Type=="原路退款到账");
        if(settled.AmountCents!=refund.AmountCents||settled.BusinessTime is not {} settledAt)
            throw new InvalidDataException("退款到账凭据与过账金额不一致。");
        await Posting.RefundAsync(db,tx,order.Key,payment,refund.RefundId,Date(settledAt),refund.AmountCents,ct);
    }

    private static DateOnly Date(DateTimeOffset value)=>DateOnly.FromDateTime(value.UtcDateTime);
}
