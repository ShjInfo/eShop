using System.Net;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using eShop.Shop.API;
using eShop.Storage;
using eShop.WebApp.Services.Workspace;
using Npgsql;

namespace eShop.WebApp.Services.Commerce;

internal sealed record RentalSandboxPayment(Guid? PaymentId,DateTimeOffset ExpiresAt,string? PayUrl,
    DateTimeOffset? PaidAt,Guid? EventId,string? EventDigest,bool AlipayTest=false,string? TestReply=null);
internal sealed record RentalSandboxRefund(Guid RefundId,Guid PaymentId,Guid ReturnKey,int AmountCents,
    Guid? EventId,string? EventDigest,string? TestReply=null,int? LateFeeCents=null,int? RepairFeeCents=null);
internal sealed record RentalSandboxCharge(Guid PaymentKey,Guid ShopKey,Guid OrderKey,string CurrencyCode,
    decimal Amount,DateTimeOffset PaidAt,string Outcome);
internal sealed record RentalSandboxSession(Guid PaymentId,Uri PayUrl);

internal sealed record RentalSandboxOptions(Uri? Gateway,Guid ShopKey,string? CallbackSecret,RentalSandboxPersistence Persistence,
    bool AlipayTest,bool AccountingEnabled=false)
{
    public static RentalSandboxOptions? Load(IConfiguration config,IHostEnvironment environment)
    {
        var profile=config["TestReplyProfile"];
        var alipayTest=profile=="AlipayBalance";
        if(!environment.IsDevelopment()||!string.IsNullOrWhiteSpace(profile)&&!alipayTest
            ||!Guid.TryParse(config["ShopKey"],out var shopKey)||shopKey==Guid.Empty
            ||string.IsNullOrWhiteSpace(config["ConnectionString"]))return null;
        Uri? gateway=null;
        string? secret=null;
        if(!alipayTest)
        {
            secret=config["CallbackSecret"];
            if(!Uri.TryCreate(config["Gateway"],UriKind.Absolute,out gateway)||gateway.Scheme!="http"
                ||gateway.Host!="127.0.0.1"||gateway.AbsolutePath!="/"||gateway.Query.Length!=0
                ||gateway.Fragment.Length!=0||gateway.UserInfo.Length!=0||secret is not {Length:>=32})return null;
        }
        var pg=new NpgsqlConnectionStringBuilder(config["ConnectionString"]);
        if(pg.Host!="127.0.0.1"||pg.Database?.StartsWith("eshop_rental_",StringComparison.Ordinal)!=true)return null;
        var protection=new DurableAttachmentProtection("eShop.RentalEvidence.v1",config["KeyDirectory"],
            config["KeyBackupDirectory"],config["CertificateThumbprint"],environment,config["PreviousCertificateThumbprints"]);
        var ledger=config.GetValue<bool>("LedgerEnabled");
        var accounting=config.GetValue<bool>("AccountingEnabled");
        if(accounting&&(!ledger||alipayTest))return null;
        return new(gateway,shopKey,secret,new(pg.ConnectionString,protection,ledger,accounting),alipayTest,accounting);
    }
}

internal sealed partial class RentalSimulationStore
{
    private static readonly HttpClient SandboxClient=new(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false})
        {Timeout=TimeSpan.FromSeconds(8)};
    public RentalSandboxOptions? Sandbox {get;}

    public Task<byte[]> EvidenceBytesAsync(Guid key,RentalEvidence evidence,CancellationToken ct)=>
        Sandbox is {} sandbox?sandbox.Persistence.ReadAttachmentAsync(key,evidence,ct):Task.FromResult(evidence.Bytes);

    public async Task DispatchSandboxAsync(RentalSimulationOrder order,CancellationToken ct)
    {
        if(Sandbox is not {} options)return;
        if(options.AlipayTest)
        {
            await DispatchAlipayTestAsync(order,options.ShopKey,ct);
            return;
        }
        if(order.SandboxPayment?.AlipayTest==true)throw Rejected("订单付款方式与当前隔离通道不符。");
        if(order.Stage==RentalSimulationStage.AwaitingPayment&&order.SandboxPayment is {PaymentId:null} payment)
        {
            using var response=await SandboxClient.PostAsJsonAsync(new Uri(options.Gateway!,"/api/payments"),
                new {order.ShopId,options.ShopKey,OrderKey=order.Key,Amount=Total(order),CurrencyCode="CNY",payment.ExpiresAt},ct);
            response.EnsureSuccessStatusCode();
            var session=await response.Content.ReadFromJsonAsync<RentalSandboxSession>(ct);
            if(session is null||session.PaymentId==Guid.Empty||session.PayUrl is not {IsAbsoluteUri:true}
                ||session.PayUrl!=new Uri(options.Gateway!,$"/pay/{session.PaymentId:D}"))
                throw new HttpRequestException("Invalid sandbox payment session.");
            await Gate.WaitAsync(ct);
            try
            {
                var latest=await ReadAsync(order.Key,ct)??throw MissingOrder();
                if(latest.SandboxPayment is not {} current||current.PaymentId is {} previous&&previous!=session.PaymentId)
                    throw Rejected("支付沙箱会话与订单已绑定的付款不一致。");
                if(current.PaymentId is null)
                    await WriteAsync(latest with {SandboxPayment=current with {PaymentId=session.PaymentId,PayUrl=session.PayUrl.AbsoluteUri}},ct);
            }
            finally{Gate.Release();}
        }
        if(order.Stage==RentalSimulationStage.RefundPending&&order.SandboxRefund is {} refund)
        {
            var url=new Uri(options.Gateway!,$"/api/payments/{refund.PaymentId:D}/refunds");
            var body=JsonSerializer.SerializeToUtf8Bytes(new {refund.RefundId,Amount=refund.AmountCents/100m,refund.ReturnKey},ShopRefundSignature.Json);
            var timestamp=DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var signature=ShopRefundSignature.SignPayload("mockpay-refund-command-v1",options.CallbackSecret!,timestamp,url.AbsolutePath,body);
            using var request=new HttpRequestMessage(HttpMethod.Post,url){Content=new ByteArrayContent(body)};
            request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
            request.Headers.Add("X-MockPay-Shop-Id",order.ShopId.ToString(CultureInfo.InvariantCulture));
            request.Headers.Add(ShopRefundSignature.TimestampHeader,timestamp);
            request.Headers.Add(ShopRefundSignature.SignatureHeader,Convert.ToHexString(signature));
            using var response=await SandboxClient.SendAsync(request,ct);
            response.EnsureSuccessStatusCode();
        }
    }

    public async Task<string> ApplySandboxPaymentAsync(int shopId,RentalSandboxCharge callback,PaymentWebhookEnvelope envelope,CancellationToken ct,
        string? testReply=null)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var order=await RequireSandboxOrderAsync(shopId,callback.ShopKey,callback.OrderKey,ct);
            var payment=order.SandboxPayment!;
            if(payment.AlipayTest!=(testReply is not null)||payment.AlipayTest!=Sandbox!.AlipayTest)
                throw Rejected("付款结果来源与订单通道不符。");
            if(callback.PaymentKey==Guid.Empty||callback.PaymentKey!=payment.PaymentId||callback.Amount!=Total(order)
                ||callback.CurrencyCode!="CNY"||callback.PaidAt<=DateTimeOffset.UnixEpoch||callback.PaidAt>DateTimeOffset.UtcNow.AddMinutes(5))
                throw Rejected("付款回调与原订单不匹配。");
            var digest=Convert.ToHexString(envelope.Fingerprint);
            var paid=callback.Outcome=="succeeded";
            var failure=callback.Outcome is "failed" or "expired" or "canceled";
            if(!paid&&!failure)throw Rejected("沙箱付款状态无效。");
            if(payment.EventId is not null)
            {
                if(payment.EventId!=envelope.EventId||payment.EventDigest!=digest)
                    throw Rejected("付款回调已登记不同的事件。");
                return paid?(payment.PaidAt is not null?"Applied":"RefundRequired"):callback.Outcome;
            }
            if(order.Stage!=RentalSimulationStage.AwaitingPayment)throw Rejected("当前订单不可确认付款。");
            var applied=paid&&callback.PaidAt<=payment.ExpiresAt;
            order=order with {SandboxPayment=payment with
                {PaidAt=applied?callback.PaidAt:null,EventId=envelope.EventId,EventDigest=digest,TestReply=testReply}};
            var actor=payment.AlipayTest?"支付宝协议测试应答":"MockPay";
            var eventLabel=payment.AlipayTest?"测试结果":"签名事件";
            var detail=$"付款 {callback.PaymentKey:D} · {eventLabel} {envelope.EventId:D}";
            var updated=applied?Move(order,RentalSimulationStage.Paid,
                Receipt(order,"租金付款",detail,order.Agreement.RentCents,at:callback.PaidAt,actor:actor),
                Receipt(order,"押金付款",detail,order.Agreement.DepositCents,at:callback.PaidAt,actor:actor)):
                Move(order,RentalSimulationStage.PaymentFailed,Receipt(order,"沙箱付款未入账",
                    detail+(paid?" · 超过付款时限，待渠道核对。":" · "+callback.Outcome),actor:actor));
            await WriteAsync(updated,ct);
            return applied?"Applied":paid?"RefundRequired":callback.Outcome;
        }
        finally{Gate.Release();}
    }

    public async Task<bool> ApplySandboxRefundAsync(int shopId,ShopRefundConfirmation callback,PaymentWebhookEnvelope envelope,CancellationToken ct,
        string? testReply=null)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var order=await RequireSandboxOrderAsync(shopId,callback.ShopKey,callback.PlatformShopOrderKey,ct);
            var payment=order.SandboxPayment!;
            if(payment.AlipayTest!=(testReply is not null)||payment.AlipayTest!=Sandbox!.AlipayTest)
                throw Rejected("退款结果来源与订单通道不符。");
            if(!callback.IsValid()||order.SandboxRefund is not {} refund||refund.PaymentId!=payment.PaymentId
                ||callback.PaidOnUtc!=payment.PaidAt||callback.PaidAmount!=Total(order)||callback.RefundKey!=refund.RefundId
                ||callback.ReturnKey!=refund.ReturnKey||callback.Amount!=refund.AmountCents/100m)
                throw Rejected("退款回调与原付款或已批准的退款请求不符。");
            var digest=Convert.ToHexString(envelope.Fingerprint);
            if(refund.EventId is not null)
            {
                if(refund.EventId==envelope.EventId&&refund.EventDigest==digest)return false;
                throw Rejected("这笔退款已登记不同的事件。");
            }
            if(order.Stage!=RentalSimulationStage.RefundPending)
                throw Rejected("验收或复核完成前不得执行退款。");
            var request=order.Receipts.Single(r=>r.Type=="原路退款申请");
            var settled=order with {SandboxRefund=refund with {EventId=envelope.EventId,EventDigest=digest,TestReply=testReply}};
            var actor=payment.AlipayTest?"支付宝协议测试应答":"MockPay";
            var eventLabel=payment.AlipayTest?"测试退款查询":"签名事件";
            await WriteAsync(Move(settled,RentalSimulationStage.Closed,
                Receipt(order,"原路退款到账",
                    $"退款 {refund.RefundId:D} · 原付款 {refund.PaymentId:D} · {eventLabel} {envelope.EventId:D} · 申请 {request.Number}",
                    refund.AmountCents,request.RelatedReceipt,callback.OccurredOnUtc,actor)),ct);
            return true;
        }
        finally{Gate.Release();}
    }

    private async Task<RentalSimulationOrder> RequireSandboxOrderAsync(int shopId,Guid shopKey,Guid key,CancellationToken ct)
    {
        if(Sandbox is null||Sandbox.ShopKey!=shopKey||Accounts?.ShopId!=shopId||key==Guid.Empty)throw MissingOrder();
        var order=await ReadAsync(key,ct);
        if(order is not {SandboxPayment:not null}||order.Participants!=Accounts||order.ShopId!=shopId
            ||order.Agreement.DraftKey!=DraftKey)throw MissingOrder();
        return order;
    }

    private static decimal Total(RentalSimulationOrder order)=>((long)order.Agreement.RentCents+order.Agreement.DepositCents)/100m;
}
