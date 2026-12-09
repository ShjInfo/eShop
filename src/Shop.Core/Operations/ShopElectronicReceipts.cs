using System.Net.Mail;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace eShop.Shop.API;

internal sealed record ElectronicReceiptToken(string? Token);
internal sealed record ElectronicInvoiceInput(string? Token,string? Title,string? TaxNumber,string? Email,string? Phone);
internal sealed record ElectronicInvoiceStatus(string Status);

internal static partial class ShopPos
{
    internal static Task IssueElectronicReceiptAsync(NpgsqlConnection db,NpgsqlTransaction tx,long orderId,CancellationToken ct) =>
        db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosElectronicReceipt(OrderId,Token,ExpiresOnUtc)
            SELECT @orderId,@token,clock_timestamp()+make_interval(days => s.PosReceiptValidityDays)
            FROM dbo.ShopOrder o CROSS JOIN dbo.ShopInstance s WHERE o.Id=@orderId
            """,new {orderId,token=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))},tx,ct));

    internal static async Task RevokeElectronicReceiptAsync(NpgsqlConnection db,Guid actor,string mode,long orderId,CancellationToken ct)
    {
        await using var tx=await db.BeginTransactionAsync(ct);
        var revoked=await db.ExecuteScalarAsync<Guid?>(Cmd("""
            UPDATE dbo.PosElectronicReceipt r SET RevokedOnUtc=clock_timestamp()
            FROM dbo.ShopOrder o JOIN dbo.PosTerminal t ON t.Id=o.PosTerminalId
            WHERE r.OrderId=@orderId AND r.OrderId=o.Id AND t.Mode=@mode AND r.RevokedOnUtc IS NULL
            RETURNING o.ShopOrderKey
            """,new {orderId,mode},tx,ct));
        if(revoked is { } key)
            await Audit(db,tx,actor,"ElectronicReceipt",key,"Revoke",new {orderId},ct);
        await tx.CommitAsync(ct);
    }

    internal static async Task<ElectronicInvoiceStatus> RecordInvoiceStatusAsync(
        NpgsqlConnection db, Guid actor, string mode, long orderId, ElectronicInvoiceStatus input, CancellationToken ct)
    {
        if(input.Status is not ("Issued" or "Rejected"))
            throw Invalid("发票申请只能标记为已开票或驳回。");
        await using var tx=await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        var request=await db.QuerySingleOrDefaultAsync<InvoiceState>(Cmd("""
            SELECT i.RequestKey,i.Status FROM dbo.PosInvoiceRequest i
            JOIN dbo.ShopOrder o ON o.Id=i.OrderId JOIN dbo.PosTerminal t ON t.Id=o.PosTerminalId
            WHERE i.OrderId=@orderId AND t.Mode=@mode FOR UPDATE OF i
            """,new {orderId,mode},tx,ct))
            ??throw new ShopOperationException("发票申请不存在。",404,"invoice_not_found");
        if(request.Status!=input.Status)
        {
            if(request.Status!="Pending")
                throw Conflict("发票申请已处理。","invoice_already_handled");
            await db.ExecuteAsync(Cmd("UPDATE dbo.PosInvoiceRequest SET Status=@Status WHERE OrderId=@orderId",
                new {input.Status,orderId},tx,ct));
            await Audit(db,tx,actor,"PosInvoiceRequest",request.RequestKey,"RecordStatus",new {orderId,input.Status},ct);
        }
        await tx.CommitAsync(ct);
        return input;
    }

    private sealed record InvoiceState(Guid RequestKey,string Status);

    internal static async Task<object> ReadElectronicReceiptAsync(NpgsqlConnection db,string? token,CancellationToken ct)
    {
        var link=await FindElectronicReceiptAsync(db,null,token,ct);
        if(link.Mode=="pickup")
        {
            var header=await db.QuerySingleAsync<PickupReceiptHeader>(Cmd("""
                SELECT o.OrderNumber ReceiptNumber,s.Name ShopName,t.Name Terminal,o.CreatedOnUtc,
                       p.CompletedBy Cashier,o.Subtotal,o.PayableAmount Amount,o.DiscountAmount Discount,
                       o.RefundedAmount,o.PaymentStatus::int PaymentStatus
                FROM dbo.StorePickup p JOIN dbo.ShopOrder o ON o.Id=p.OrderId
                JOIN dbo.PosTerminal t ON t.Id=p.TerminalId CROSS JOIN dbo.ShopInstance s
                WHERE p.OrderId=@OrderId AND s.Id=1
                """,link,null,ct));
            var lines=await db.QueryAsync<PickupReceiptLine>(Cmd("""
                SELECT ProductName,Quantity,UnitPrice,LineTotal Amount
                FROM dbo.ShopOrderItem WHERE ShopOrderId=@OrderId ORDER BY Id
                """,link,null,ct));
            return new {header.ReceiptNumber,header.ShopName,header.Terminal,header.CreatedOnUtc,
                Cashier=header.Cashier.ToString("N")[..8],header.Subtotal,header.Amount,header.Discount,
                header.RefundedAmount,PaymentStatus=header.PaymentStatus==2?"Paid":"Pending",
                Method="线上支付",Received=header.Amount,Tax=0,ChangeDue=0,Lines=lines,
                InvoiceStatus=await db.ExecuteScalarAsync<string?>(Cmd("SELECT Status FROM dbo.PosInvoiceRequest WHERE OrderId=@OrderId",link,null,ct))};
        }
        var receipt=await ReceiptAsync(db,link.OrderId,link.Mode,null,ct);
        return new
        {
            receipt.ReceiptNumber,receipt.ShopName,receipt.ShopAddress,receipt.Terminal,receipt.ShiftId,receipt.CreatedOnUtc,
            Cashier=receipt.Cashier.ToString("N")[..8],
            Subtotal=receipt.Amount+receipt.Discount,receipt.Amount,receipt.Tax,receipt.Discount,receipt.PointsRedeemed,
            receipt.Method,ManualQr=receipt.Reference is not null,receipt.Received,receipt.ChangeDue,receipt.RefundedAmount,
            receipt.PaymentStatus,Lines=receipt.Lines.Select(line=>new {line.ProductName,line.Quantity,line.UnitPrice,line.Amount,line.Discount}),
            InvoiceStatus=await db.ExecuteScalarAsync<string?>(Cmd("SELECT Status FROM dbo.PosInvoiceRequest WHERE OrderId=@OrderId",link,null,ct))
        };
    }

    internal static async Task<ElectronicInvoiceStatus> SubmitElectronicInvoiceAsync(NpgsqlConnection db,ElectronicInvoiceInput input,CancellationToken ct)
    {
        var title=input.Title?.Trim();
        var tax=string.IsNullOrWhiteSpace(input.TaxNumber)?null:input.TaxNumber.Trim().ToUpperInvariant();
        var email=string.IsNullOrWhiteSpace(input.Email)?null:input.Email.Trim();
        var phone=string.IsNullOrWhiteSpace(input.Phone)?null:input.Phone.Trim();
        if(string.IsNullOrWhiteSpace(title)||title.Length>150||title.Any(char.IsControl)||
            (tax is not null && (tax.Length is <8 or >32 || !tax.All(char.IsAsciiLetterOrDigit)))||
            (email is null && phone is null)||
            (email is not null && (email.Length>254||!MailAddress.TryCreate(email,out var parsed)||parsed.Address!=email))||
            (phone is not null && (phone.Length is <7 or >32 || !phone.All(ch=>char.IsAsciiDigit(ch)||ch is '+' or '-' or ' '))))
            throw Invalid("请填写有效的发票抬头、税号及邮箱或联系电话。");
        await using var tx=await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        var link=await FindElectronicReceiptAsync(db,tx,input.Token,ct);
        var amount=await db.ExecuteScalarAsync<decimal>(Cmd("""
            SELECT COALESCE(p.Amount-p.RefundedAmount,o.ConfirmedPaidAmount-o.RefundedAmount)
            FROM dbo.ShopOrder o LEFT JOIN dbo.PosPayment p ON p.ShopOrderId=o.Id
            WHERE o.Id=@OrderId FOR UPDATE OF o
            """,link,tx,ct));
        if(amount<=0)throw Conflict("全额退款的小票不能申请发票。","invoice_amount_unavailable");
        var key=await db.ExecuteScalarAsync<Guid?>(Cmd("""
            INSERT INTO dbo.PosInvoiceRequest(OrderId,Title,TaxNumber,Email,Phone,Amount)
            VALUES(@OrderId,@title,@tax,@email,@phone,@amount) ON CONFLICT(OrderId) DO NOTHING RETURNING RequestKey
            """,new {link.OrderId,title,tax,email,phone,amount},tx,ct));
        if(key is null)throw Conflict("此订单已提交发票申请。","invoice_already_requested");
        await ShopAuditWriter.WriteAsync(db,tx,"PosInvoiceRequest",key.Value,"Apply",null,null,new {link.OrderId,amount},ct);
        await tx.CommitAsync(ct);
        return new("Pending");
    }

    private static async Task<ElectronicReceiptLink> FindElectronicReceiptAsync(NpgsqlConnection db,NpgsqlTransaction? tx,string? token,CancellationToken ct)
    {
        if(token is not {Length:64}||token.AsSpan().IndexOfAnyExcept("0123456789abcdef")>=0)
            throw new ShopOperationException("小票链接无效或已失效。",404,"receipt_not_found");
        return await db.QuerySingleOrDefaultAsync<ElectronicReceiptLink>(Cmd("""
            SELECT r.OrderId,COALESCE(t.Mode,'pickup') Mode FROM dbo.PosElectronicReceipt r JOIN dbo.ShopOrder o ON o.Id=r.OrderId
            LEFT JOIN dbo.PosTerminal t ON t.Id=o.PosTerminalId LEFT JOIN dbo.StorePickup pickup ON pickup.OrderId=o.Id
            WHERE r.Token=@token AND r.RevokedOnUtc IS NULL AND r.ExpiresOnUtc>clock_timestamp()
              AND (t.Id IS NOT NULL OR pickup.CompletedAt IS NOT NULL)
            """+(tx is null?"":" FOR SHARE OF r"),new {token},tx,ct))
            ??throw new ShopOperationException("小票链接无效或已失效。",404,"receipt_not_found");
    }
    private sealed record ElectronicReceiptLink(long OrderId,string Mode);
    private sealed record PickupReceiptHeader(string ReceiptNumber,string ShopName,string Terminal,DateTime CreatedOnUtc,
        Guid Cashier,decimal Subtotal,decimal Amount,decimal Discount,decimal RefundedAmount,int PaymentStatus);
    private sealed record PickupReceiptLine(string ProductName,decimal Quantity,decimal UnitPrice,decimal Amount)
    {
        public decimal Discount=>0;
    }
}

internal static class ShopElectronicReceiptEndpoints
{
    private static readonly PartitionedRateLimiter<HttpContext> Limiter=PartitionedRateLimiter.Create<HttpContext,string>(context=>
        RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString()??"unknown",
            _=>new FixedWindowRateLimiterOptions {PermitLimit=30,Window=TimeSpan.FromMinutes(1),AutoReplenishment=true}));

    internal static void MapElectronicReceipts(this IEndpointRouteBuilder routes,
        Func<HttpContext,CancellationToken,Task<ShopOperationsRepository>> repository)
    {
        var group=routes.MapGroup("/r").AllowAnonymous();
        group.AddEndpointFilter(async(invocation,next)=>
        {
            var context=invocation.HttpContext;
            SetHeaders(context);
            if(!HttpMethods.IsGet(context.Request.Method))
            {
                using var lease=Limiter.AttemptAcquire(context);
                if(!lease.IsAcquired)
                {
                    context.Response.Headers.RetryAfter="60";
                    return Results.Problem("请求过多，请稍后再试。",statusCode:429,type:"receipt_rate_limited");
                }
            }
            try { return await next(invocation); }
            catch(ShopOperationException error)
            { return Results.Problem(error.Message,statusCode:error.StatusCode,type:error.Type); }
            catch(BadHttpRequestException error) when(error.StatusCode is 423 or 503)
            { return Results.Problem("店铺暂不可访问。",statusCode:error.StatusCode); }
        });
        group.MapGet("",(HttpContext context)=>
        {
            var nonce=Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
            context.Response.Headers.ContentSecurityPolicy=$"default-src 'none'; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            return Results.Content(Page.Replace("NONCE",nonce,StringComparison.Ordinal),"text/html; charset=utf-8");
        });
        group.MapPost("/read",async(HttpContext c,ElectronicReceiptToken request,CancellationToken ct)=>
        {
            await using var db=await (await repository(c,ct)).OpenAsync(ct);
            return Results.Ok(await ShopPos.ReadElectronicReceiptAsync(db,request.Token,ct));
        });
        group.MapPost("/invoice",async(HttpContext c,ElectronicInvoiceInput request,CancellationToken ct)=>
        {
            await using var db=await (await repository(c,ct)).OpenAsync(ct);
            return Results.Ok(await ShopPos.SubmitElectronicInvoiceAsync(db,request,ct));
        });
    }

    private static void SetHeaders(HttpContext c)
    {
        c.Response.Headers.CacheControl="no-store";
        c.Response.Headers.XContentTypeOptions="nosniff";
        c.Response.Headers["Referrer-Policy"]="no-referrer";
        c.Response.Headers["X-Robots-Tag"]="noindex, nofollow";
    }

    private const string Page="""
        <!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>电子小票</title><style nonce="NONCE">
        body{color:#19332c;background:#f6f8f6;font:16px system-ui;margin:0}main{max-width:38rem;margin:auto;padding:1.5rem}
        section,form{background:white;padding:1rem;margin:1rem 0;border-radius:.6rem}label{display:block;margin:.6rem 0}
        input{font:inherit;padding:.5rem;width:100%;box-sizing:border-box;border:1px solid #527467;border-radius:.3rem}
        button{font:inherit;background:#135848;color:white;border:0;border-radius:.3rem;padding:.65rem 1rem}p{overflow-wrap:anywhere}
        </style><main><h1>电子小票</h1><p id="message" role="status">正在读取小票…</p>
        <section id="receipt" hidden></section><form id="invoice" hidden><h2>申请发票</h2>
        <label>发票抬头<input name="title" maxlength="150" required></label>
        <label>税号（选填）<input name="taxNumber" maxlength="32"></label>
        <label>邮箱<input name="email" type="email" maxlength="254"></label>
        <label>联系电话<input name="phone" type="tel" maxlength="32"></label>
        <p>邮箱和联系电话至少填写一项。</p><button>提交发票申请</button></form></main>
        <script nonce="NONCE">
        const token=location.hash.slice(1), message=document.getElementById('message');
        const receipt=document.getElementById('receipt'), invoice=document.getElementById('invoice');
        const path=location.pathname.replace(/\/$/,'');
        const money=n=>Number(n).toFixed(2);
        function line(text){const p=document.createElement('p');p.textContent=text;receipt.append(p);}
        async function post(action,data){
          const response=await fetch(path+'/'+action,{method:'POST',headers:{'Content-Type':'application/json'},
            body:JSON.stringify({...data,token}),cache:'no-store',credentials:'omit'});
          const json=await response.json();
          if(!response.ok)throw new Error(json.detail||'小票暂不可用。');
          return json;
        }
        function invoiceStatus(value){return {Pending:'待开票',Issued:'已开票',Rejected:'已驳回'}[value]||'已提交';}
        async function load(){
          try {
            if(!/^[0-9a-f]{64}$/.test(token))throw new Error('小票链接无效或已失效。');
            const r=await post('read',{});
            message.textContent='';
            line(r.shopName+' · '+r.receiptNumber);
            if(r.shopAddress)line(r.shopAddress);
            line(r.createdOnUtc.replace('T',' ').slice(0,19)+' UTC · '+r.terminal+' · 班次 '+r.shiftId+' · 收银员 '+r.cashier);
            r.lines.forEach(i=>line(i.productName+' · '+i.quantity+' × '+money(i.unitPrice)+' · ¥'+money(i.amount)));
            line('小计 ¥'+money(r.subtotal)+' · 优惠 ¥'+money(r.discount)+' · 税额 ¥'+money(r.tax)+' · 应付 ¥'+money(r.amount));
            if(r.pointsRedeemed)line('抵扣积分 '+r.pointsRedeemed);
            line((r.manualQr?'手工扫码':{Cash:'现金',BankCard:'银行卡',AggregateQr:'聚合扫码'}[r.method]||r.method)
              +' · 实收 ¥'+money(r.received)+' · 找零 ¥'+money(r.changeDue));
            line('累计退款 ¥'+money(r.refundedAmount)+(r.refundedAmount>=r.amount?' · 已全额退款':''));
            if(r.invoiceStatus)line('发票申请 · '+invoiceStatus(r.invoiceStatus));
            receipt.hidden=false;
            invoice.hidden=!!r.invoiceStatus||r.refundedAmount>=r.amount;
          }catch(e){message.textContent=e.message;}
        }
        invoice.addEventListener('submit',async e=>{
          e.preventDefault();const button=invoice.querySelector('button');button.disabled=true;
          try{const status=await post('invoice',Object.fromEntries(new FormData(invoice)));invoice.reset();invoice.hidden=true;line('发票申请 · '+invoiceStatus(status.status));}
          catch(err){message.textContent=err.message;}
          finally{button.disabled=false;}
        });
        load();
        </script></html>
        """;
}
