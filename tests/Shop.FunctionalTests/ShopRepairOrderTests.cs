using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    private async Task VerifyRepairOrdersAsync(HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,Random random,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        var buyer=Guid.NewGuid();
        var quoteId=Guid.NewGuid();
        var orderKey=Guid.NewGuid();
        var extraOrderKey=Guid.NewGuid();
        var visitFee=RandomPrice(random,1800,4700);
        var laborRate=RandomPrice(random,82,316);
        var laborMinutes=random.Next(45,120);
        var partPrice=RandomPrice(random,580,2310);
        var partCount=random.Next(2,5);
        var extraPartCount=random.Next(1,4);
        var actualMinutes=laborMinutes-random.Next(3,23);
        var used=partCount-1;
        var usedExtra=extraPartCount-1;
        var total=visitFee+laborRate*laborMinutes+partPrice*partCount;
        var extraTotal=extraPartCount*partPrice;
        var earned=visitFee+laborRate*actualMinutes+partPrice*used;
        var expectedRefund=total-earned;
        var refundExtra=partPrice;
        var quote=new{quoteId,buyer,address="隔离验收上门地址",workScope="安装吸顶灯",visitFee,laborRate,laborMinutes,
            partName="技术人员自带固定件",partPrice,partCount};
        var quotePath=$"{root}/commerce/repair-quotes/{quoteId}";
        var seller=$"{root}/api/repair/orders/{orderKey}";
        var customer=$"{root}/commerce/repair-orders/{orderKey}";
        var buyerCase=$"{root}/commerce/orders/{orderKey}/dispute";
        var adminCase=$"{root}/api/order-dispute-review/{orderKey}";
        var settlement=$"{root}/api/repair-refunds/{orderKey}";
        await Read(HttpMethod.Post,root+"/api/repair/quotes",Owner,quote);
        await Expect(HttpMethod.Get,quotePath,Guid.NewGuid(),HttpStatusCode.NotFound);
        var shown=await Read(HttpMethod.Get,quotePath,buyer);
        Assert.AreEqual(total,shown.GetProperty("total").GetDecimal());
        Assert.AreEqual(visitFee,shown.GetProperty("visitFee").GetDecimal());
        Assert.AreEqual(laborRate,shown.GetProperty("laborRate").GetDecimal());
        Assert.AreEqual(partPrice,shown.GetProperty("partPrice").GetDecimal());
        var checkout=new{requestId=orderKey,expectedTotal=total};
        await Expect(HttpMethod.Post,quotePath+"/checkout",buyer,HttpStatusCode.Conflict,checkout with{expectedTotal=total-0.01m});
        var ordered=await Read(HttpMethod.Post,quotePath+"/checkout",buyer,checkout);
        Assert.HasCount(3,ordered.GetProperty("items").EnumerateArray().ToArray());
        await Expect(HttpMethod.Post,seller+"/start",Owner,HttpStatusCode.Conflict);
        await pay(ordered,orderKey);
        await Read(HttpMethod.Post,seller+"/start",Owner);
        var proposed=await Read(HttpMethod.Post,seller+"/change",Owner,new{partCount=extraPartCount,note="现场需增加同款固定件"});
        var changeId=proposed.GetProperty("changeId").GetGuid();
        var viewed=await Read(HttpMethod.Get,customer+"/change",buyer);
        Assert.AreEqual(extraTotal,viewed.GetProperty("total").GetDecimal());
        var report=new{quantities=new{visitDone=true,laborMinutes=actualMinutes,partsUsed=used,extraPartsUsed=extraPartCount},
            note="现场记录上门、安装分钟与实际用件"};
        await Expect(HttpMethod.Post,seller+"/report",Owner,HttpStatusCode.Conflict,report);
        var add=new{requestId=extraOrderKey,changeId,expectedTotal=extraTotal};
        await Expect(HttpMethod.Post,customer+"/change-checkout",Owner,HttpStatusCode.NotFound,add);
        await Expect(HttpMethod.Post,customer+"/change-checkout",buyer,HttpStatusCode.Conflict,add with{expectedTotal=extraTotal+0.01m});
        var extraOrder=await Read(HttpMethod.Post,customer+"/change-checkout",buyer,add);
        await Expect(HttpMethod.Post,seller+"/report",Owner,HttpStatusCode.Conflict,report);
        await pay(extraOrder,extraOrderKey);
        var recorded=await Read(HttpMethod.Post,seller+"/report",Owner,
            report with{quantities=report.quantities with{extraPartsUsed=usedExtra}});
        var reportId=recorded.GetProperty("reportId").GetGuid();
        Assert.AreEqual(reportId,(await Read(HttpMethod.Get,customer+"/report",buyer)).GetProperty("reportId").GetGuid());
        await Expect(HttpMethod.Post,$"{customer}/reports/{reportId}/accept",buyer,HttpStatusCode.Conflict);

        var opened=await Read(HttpMethod.Post,buyerCase,buyer,new{reason="安装提前结束，两笔均有未使用配件"});
        await Read(HttpMethod.Post,buyerCase+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="核对实际安装时长和使用件数"});
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,
            new{requestId=Guid.NewGuid(),statement="上门已完成，确认剩余配件未安装且未移交"});
        var accepted=new{visitDone=true,laborMinutes=actualMinutes,partsUsed=used,extraPartsUsed=usedExtra};
        var verdict=new{accepted,reason="保留上门费，人工与配件按实际确认，未使用部分由原支付退回"};
        await Expect(HttpMethod.Post,settlement,Admin,HttpStatusCode.Conflict,verdict with{accepted=accepted with{laborMinutes=actualMinutes+1}});
        settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
        var adjusted=await Read(HttpMethod.Post,settlement,Admin,verdict);
        Assert.AreEqual(expectedRefund+refundExtra,adjusted.GetProperty("amount").GetDecimal());
        var parts=adjusted.GetProperty("refunds").EnumerateArray().ToArray();
        Assert.HasCount(2,parts);
        var refundKey=parts.Single(p=>p.GetProperty("orderKey").GetGuid()==orderKey).GetProperty("refundKey").GetGuid();
        var extraRefundKey=parts.Single(p=>p.GetProperty("orderKey").GetGuid()==extraOrderKey).GetProperty("refundKey").GetGuid();
        await Expect(HttpMethod.Post,adminCase+"/refund",Admin,HttpStatusCode.Conflict,new{refundKey});
        settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
        await db.ExecuteAsync("UPDATE dbo.RepairRefund SET NextAttempt=clock_timestamp() WHERE RefundKey IN (@refundKey,@extraRefundKey)",
            new{refundKey,extraRefundKey});
        Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,settlement,Admin,verdict)).GetProperty("refundKey").GetGuid());
        await wait(async()=>await db.ExecuteScalarAsync<int>(
            "SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey IN (@refundKey,@extraRefundKey)",new{refundKey,extraRefundKey})==2);
        Assert.AreEqual("closed",(await Read(HttpMethod.Post,adminCase+"/refund",Admin,new{refundKey})).GetProperty("state").GetString());
        var rows=(await db.QueryAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                coalesce(a.Amount,0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
            FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
            LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
            JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
            WHERE o.ShopOrderKey IN (@orderKey,@extraOrderKey)
            """,new{orderKey,extraOrderKey})).ToArray();
        Assert.HasCount(2,rows);
        var main=rows.Single(r=>r.OrderKey==orderKey);
        var extra=rows.Single(r=>r.OrderKey==extraOrderKey);
        Assert.AreEqual(total,main.Paid);
        Assert.AreEqual(earned,main.Earned);
        Assert.AreEqual(expectedRefund,main.Amount);
        Assert.AreEqual(extraTotal,extra.Paid);
        Assert.AreEqual(extraTotal-refundExtra,extra.Earned);
        Assert.AreEqual(refundExtra,extra.Amount);
        Assert.AreEqual(0m,main.Residual+extra.Residual);
        await VerifyGatewayRefundAsync(gateway,main.PaymentKey,orderKey,expectedRefund);
        await VerifyGatewayRefundAsync(gateway,extra.PaymentKey,extraOrderKey,refundExtra);
        Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.InventoryReservation"));
        foreach(var row in rows)
            TestContext.WriteLine($"REPAIR_PROOF\t{quoteId}\t{changeId}\t{reportId}\t{opened.GetProperty("id").GetGuid()}\t{row.OrderKey}\t{row.PaymentKey}\t{row.RefundKey}\t{row.FundTransactionId}\t{visitFee}\t{laborRate}\t{laborMinutes}\t{actualMinutes}\t{partPrice}\t{partCount}\t{used}\t{extraPartCount}\t{usedExtra}\t{row.Paid}\t{row.Earned}\t{row.Amount}");

        var fullQuoteId=Guid.NewGuid();
        var fullKey=Guid.NewGuid();
        await Read(HttpMethod.Post,root+"/api/repair/quotes",Owner,quote with{quoteId=fullQuoteId});
        await pay(await Read(HttpMethod.Post,$"{root}/commerce/repair-quotes/{fullQuoteId}/checkout",buyer,
            checkout with{requestId=fullKey}),fullKey);
        var fullSeller=$"{root}/api/repair/orders/{fullKey}";
        await Read(HttpMethod.Post,fullSeller+"/start",Owner);
        var fullReport=(await Read(HttpMethod.Post,fullSeller+"/report",Owner,
            report with{quantities=new{visitDone=true,laborMinutes,partsUsed=partCount,extraPartsUsed=0}}))
            .GetProperty("reportId").GetGuid();
        await Read(HttpMethod.Post,$"{root}/commerce/repair-orders/{fullKey}/reports/{fullReport}/accept",buyer);
        var full=await db.QuerySingleAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                a.Amount AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
            FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
            JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
            LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
            WHERE o.ShopOrderKey=@fullKey AND o.OrderStatus=6 AND o.DeliveryStatus=2
            """,new{fullKey});
        Assert.AreEqual(total,full.Earned);
        Assert.AreEqual(0m,full.Residual);
        Assert.IsNull(full.RefundKey);
        TestContext.WriteLine($"REPAIR_COMPLETE\t{fullQuoteId}\t{fullKey}\t{full.PaymentKey}\t{fullReport}\t{total}");

        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }

        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode expected,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(expected,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }
}
