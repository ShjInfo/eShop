using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace eShop.WebApp.Services.Commerce;

internal static class RentalLedger
{
    private sealed record Entry(string Kind,string ReceiptNumber,string? RelatedReceipt,int? AmountCents,
        int? DepositAppliedCents,Guid PaymentId,Guid? RefundId,Guid? EventId,string? EventDigest,Guid? AgreementId,
        string? Actor,DateTimeOffset RecordedAt);

    public static async Task AppendAsync(NpgsqlConnection db,NpgsqlTransaction tx,RentalSimulationOrder order,
        JsonSerializerOptions json,CancellationToken ct)
    {
        var entries=order.Receipts.Select(receipt=>Project(order,receipt)).OfType<Entry>().ToArray();
        if(entries.Length==0)return;
        await using var insert=new NpgsqlCommand("""
            INSERT INTO rental_order_ledger(order_id,shop_id,kind,receipt_number,related_receipt,amount_cents,
                deposit_applied_cents,payment_id,refund_id,event_id,event_digest,agreement_id,actor,recorded_at)
            SELECT $1,$2,e."kind",e."receiptNumber",e."relatedReceipt",e."amountCents",e."depositAppliedCents",
                e."paymentId",e."refundId",e."eventId",e."eventDigest",e."agreementId",e."actor",e."recordedAt"
            FROM jsonb_to_recordset($3) AS e("kind" text,"receiptNumber" text,"relatedReceipt" text,
                "amountCents" integer,"depositAppliedCents" integer,"paymentId" uuid,"refundId" uuid,
                "eventId" uuid,"eventDigest" text,"agreementId" uuid,"actor" text,"recordedAt" timestamptz)
            ON CONFLICT (order_id,kind) DO NOTHING
            """,db,tx);
        insert.Parameters.AddWithValue(order.Key);
        insert.Parameters.AddWithValue(order.ShopId);
        insert.Parameters.AddWithValue(NpgsqlDbType.Jsonb,JsonSerializer.Serialize(entries,json));
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static Entry? Project(RentalSimulationOrder order,RentalSimulationReceipt receipt)
    {
        var kind=receipt.Type switch
        {
            "租金付款"=>"rent_received",
            "押金付款"=>"deposit_received",
            "争议受理并冻结押金"=>"deposit_frozen",
            "订单见证关联"=>"witness_confirmed",
            "团长独立复核通过"=>"captain_reviewed",
            "原路退款申请"=>"refund_authorized",
            "原路退款到账"=>"refund_received",
            _=>null
        };
        if(kind is null)return null;
        var payment=order.SandboxPayment;
        if(payment is not {PaymentId:{} paymentId,PaidAt:not null})
            throw new InvalidDataException("租赁账本缺少已确认的原付款。");
        var receiptFromPayment=kind is "rent_received" or "deposit_received";
        var isRefund=kind is "refund_authorized" or "refund_received";
        var refund=isRefund?order.SandboxRefund:null;
        if(isRefund&&(refund is null||refund.PaymentId!=paymentId||refund.AmountCents!=receipt.AmountCents))
            throw new InvalidDataException("租赁账本退款与原付款或订单凭据不一致。");
        var returnSettlement=order.ReturnChecklist is not null;
        var amount=kind=="deposit_frozen"?receipt.AmountCents??order.Agreement.DepositCents:receipt.AmountCents;
        int? applied=kind=="refund_authorized"&&returnSettlement?order.Agreement.DepositCents-refund!.AmountCents:null;
        return new(kind,receipt.Number,receipt.RelatedReceipt,amount,applied,paymentId,refund?.RefundId,
            receiptFromPayment?payment.EventId:kind=="refund_received"?refund!.EventId:null,
            receiptFromPayment?payment.EventDigest:kind=="refund_received"?refund!.EventDigest:null,
            kind is "witness_confirmed" or "captain_reviewed" || isRefund?order.Cancellation?.AgreementId:null,
            receipt.Actor,receipt.RecordedAt);
    }
}
