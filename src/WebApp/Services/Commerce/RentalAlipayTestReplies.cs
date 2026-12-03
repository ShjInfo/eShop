using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.Shop.API;

namespace eShop.WebApp.Services.Commerce;

internal sealed partial class RentalSimulationStore
{
    private async Task DispatchAlipayTestAsync(RentalSimulationOrder order,Guid shopKey,CancellationToken ct)
    {
        if(order.SandboxPayment is not {AlipayTest:true} payment)
            throw Rejected("此订单未启用支付宝测试应答。");
        // The Development fixture uses stable transaction identifiers and never calls a payment provider.
        var trade=order.Key.ToString("N");
        if(order.Stage==RentalSimulationStage.AwaitingPayment)
        {
            if(payment.PaymentId is null)
            {
                await Gate.WaitAsync(ct);
                try
                {
                    var current=await RequireSandboxOrderAsync(order.ShopId,shopKey,order.Key,ct);
                    if(current.SandboxPayment is {AlipayTest:true,PaymentId:null} pending
                        &&current.Stage==RentalSimulationStage.AwaitingPayment)
                        await WriteAsync(current with {SandboxPayment=pending with {PaymentId=order.Key}},ct);
                }
                finally{Gate.Release();}
            }
            var wire=JsonSerializer.Serialize(new {alipay_trade_query_response=new
            {
                code="10000",trade_status="TRADE_SUCCESS",trade_no=trade,out_trade_no=order.Number,
                total_amount=Money(Total(order))
            }});
            using var json=JsonDocument.Parse(wire);
            var reply=json.RootElement.GetProperty("alipay_trade_query_response");
            if(!MatchesTrade(reply,trade,order.Number)||!HasValue(reply,"trade_status","TRADE_SUCCESS")
                ||!TryMoney(reply,"total_amount",out var amount)||amount!=Total(order))
                throw Rejected("付款测试应答与订单不符。");
            var acceptedAt=order.Receipts.Single(r=>r.Type=="沙箱付款请求").RecordedAt;
            await ApplySandboxPaymentAsync(order.ShopId,new(order.Key,shopKey,order.Key,"CNY",amount,acceptedAt,"succeeded"),
                TestEnvelope(order.Key,wire),ct,wire);
            return;
        }
        if(order.Stage is not (RentalSimulationStage.RefundPending or RentalSimulationStage.Closed)
            ||order.SandboxRefund is not {} refund||payment.PaidAt is not {} paidAt)return;
        var requestId=refund.RefundId.ToString("N");
        var response=JsonSerializer.Serialize(new {alipay_trade_fastpay_refund_query_response=new
        {
            code="10000",refund_status="REFUND_SUCCESS",trade_no=trade,out_trade_no=order.Number,
            out_request_no=requestId,total_amount=Money(Total(order)),refund_amount=Money(refund.AmountCents/100m)
        }});
        using var refundJson=JsonDocument.Parse(response);
        var result=refundJson.RootElement.GetProperty("alipay_trade_fastpay_refund_query_response");
        if(!MatchesTrade(result,trade,order.Number)||!HasValue(result,"refund_status","REFUND_SUCCESS")
            ||!HasValue(result,"out_request_no",requestId)||!TryMoney(result,"total_amount",out var total)||total!=Total(order)
            ||!TryMoney(result,"refund_amount",out var refunded)||refunded!=refund.AmountCents/100m)
            throw Rejected("退款测试应答与原交易或退款申请不符。");
        var requestedAt=order.Receipts.Single(r=>r.Type=="原路退款申请").RecordedAt;
        await ApplySandboxRefundAsync(order.ShopId,new(refund.RefundId,shopKey,order.Key,refund.ReturnKey,
            refunded,total,"CNY","Succeeded",paidAt,requestedAt),TestEnvelope(refund.RefundId,response),ct,response);
    }

    private static PaymentWebhookEnvelope TestEnvelope(Guid id,string response)=>
        new(id,"",0,SHA256.HashData(Encoding.UTF8.GetBytes(response)));

    private static bool MatchesTrade(JsonElement reply,string trade,string order)=>
        HasValue(reply,"code","10000")&&HasValue(reply,"trade_no",trade)&&HasValue(reply,"out_trade_no",order);

    private static bool HasValue(JsonElement reply,string name,string value)=>
        reply.TryGetProperty(name,out var property)&&property.ValueKind==JsonValueKind.String&&property.GetString()==value;

    private static bool TryMoney(JsonElement reply,string name,out decimal amount)=>
        decimal.TryParse(reply.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null,
            NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out amount);

    private static string Money(decimal amount)=>amount.ToString("0.00",CultureInfo.InvariantCulture);
}
