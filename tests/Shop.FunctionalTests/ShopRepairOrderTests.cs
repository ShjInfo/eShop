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
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait,bool applianceRepair)
    {
        const string root="/api/hosted-shops/1";
        var buyer=Guid.NewGuid();
        var quoteId=Guid.NewGuid();
        var orderKey=Guid.NewGuid();
        var extraOrderKey=Guid.NewGuid();
        var visitFee=applianceRepair?60m:RandomPrice(random,1800,4700);
        var laborRate=applianceRepair?2m:RandomPrice(random,82,316);
        var laborMinutes=applianceRepair?30:random.Next(45,120);
        var partPrice=applianceRepair?80m:RandomPrice(random,580,2310);
        var partCount=applianceRepair?1:random.Next(2,5);
        var extraPartCount=applianceRepair?2:random.Next(1,4);
        var actualMinutes=applianceRepair?20:laborMinutes-random.Next(3,23);
        var used=applianceRepair?partCount:partCount-1;
        var usedExtra=extraPartCount-1;
        var total=visitFee+laborRate*laborMinutes+partPrice*partCount;
        var extraTotal=extraPartCount*partPrice;
        var earned=visitFee+laborRate*actualMinutes+partPrice*used;
        var expectedRefund=total-earned;
        var refundExtra=partPrice;
        var quote=new{quoteId,buyer,address="隔离验收上门地址",workScope=applianceRepair?"壁挂式空调排水异常上门检修、通电试机":"安装吸顶灯",
            visitFee,laborRate,laborMinutes,partName=applianceRepair?"技术人员自带同规格排水软管（示例）":"技术人员自带固定件",partPrice,partCount};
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
        var proposed=await Read(HttpMethod.Post,seller+"/change",Owner,
            new{partCount=extraPartCount,note=applianceRepair?"现场排水线路需延长，增加同规格排水软管":"现场需增加同款固定件"});
        var changeId=proposed.GetProperty("changeId").GetGuid();
        var viewed=await Read(HttpMethod.Get,customer+"/change",buyer);
        Assert.AreEqual(extraTotal,viewed.GetProperty("total").GetDecimal());
        var report=new{quantities=new{visitDone=true,laborMinutes=applianceRepair?laborMinutes:actualMinutes,
            partsUsed=used,extraPartsUsed=extraPartCount},
            note=applianceRepair?"完成通电和排水试机；师傅申报分项人工与用件，实际分钟和件数由客户核对。":"现场记录上门、安装分钟与实际用件"};
        await Expect(HttpMethod.Post,seller+"/report",Owner,HttpStatusCode.Conflict,report);
        if(applianceRepair)
            await AssertUnsettledAsync("未确认加项",total,0m,jsonReportExpected:false);
        var add=new{requestId=extraOrderKey,changeId,expectedTotal=extraTotal};
        await Expect(HttpMethod.Post,customer+"/change-checkout",Owner,HttpStatusCode.NotFound,add);
        await Expect(HttpMethod.Post,customer+"/change-checkout",buyer,HttpStatusCode.Conflict,add with{expectedTotal=extraTotal+0.01m});
        var extraOrder=await Read(HttpMethod.Post,customer+"/change-checkout",buyer,add);
        await Expect(HttpMethod.Post,seller+"/report",Owner,HttpStatusCode.Conflict,report);
        if(applianceRepair)
            await AssertUnsettledAsync("加项已确认未付款",total,0m,jsonReportExpected:false);
        await pay(extraOrder,extraOrderKey);
        var recorded=await Read(HttpMethod.Post,seller+"/report",Owner,
            report with{quantities=report.quantities with{extraPartsUsed=applianceRepair?extraPartCount:usedExtra}});
        var reportId=recorded.GetProperty("reportId").GetGuid();
        Assert.AreEqual(reportId,(await Read(HttpMethod.Get,customer+"/report",buyer)).GetProperty("reportId").GetGuid());
        if(!applianceRepair)
            await Expect(HttpMethod.Post,$"{customer}/reports/{reportId}/accept",buyer,HttpStatusCode.Conflict);

        var opened=await Read(HttpMethod.Post,buyerCase,buyer,new{reason=applianceRepair?"试机通过，对申报人工分钟和加项用件提出异议":"安装提前结束，两笔均有未使用配件"});
        var buyerEvidence=new{requestId=Guid.NewGuid(),statement=applianceRepair?"客户核对试机及现场记录，有效人工 20 分钟，实际使用原单软管 1 件、加项软管 1 件。":"核对实际安装时长和使用件数"};
        var merchantEvidence=new{requestId=Guid.NewGuid(),statement=applianceRepair?"师傅核对开工、完工及试机记录，确认实际人工 20 分钟，另一件加项软管未安装也未移交。":"上门已完成，确认剩余配件未安装且未移交"};
        var accepted=new{visitDone=true,laborMinutes=actualMinutes,partsUsed=used,extraPartsUsed=usedExtra};
        var verdict=new{accepted,reason="保留上门费，人工与配件按实际确认，未使用部分由原支付退回"};
        if(applianceRepair)
        {
            await Expect(HttpMethod.Post,$"{customer}/reports/{reportId}/accept",buyer,HttpStatusCode.Conflict);
            await Expect(HttpMethod.Post,settlement,Owner,HttpStatusCode.Forbidden,verdict);
            await Expect(HttpMethod.Post,settlement,Admin,HttpStatusCode.Conflict,verdict);
            await AssertUnsettledAsync("争议已受理，复核前冻结",total,extraTotal,jsonReportExpected:true);
        }
        await Read(HttpMethod.Post,buyerCase+"/evidence",buyer,buyerEvidence);
        await Read(HttpMethod.Post,$"{root}/api/order-disputes/{orderKey}/evidence",Owner,merchantEvidence);
        await Expect(HttpMethod.Post,settlement,Admin,HttpStatusCode.Conflict,
            verdict with{accepted=accepted with{laborMinutes=report.quantities.laborMinutes+1}});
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
        var closed=await Read(HttpMethod.Post,adminCase+"/refund",Admin,new{refundKey});
        Assert.AreEqual("closed",closed.GetProperty("state").GetString());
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
        if(applianceRepair)
            TestContext.WriteLine("APPLIANCE_EVIDENCE\t"+JsonSerializer.Serialize(new
            {
                quote=shown, orderKey, extraOrderKey, addition=viewed, trial=recorded, disputeId=opened.GetProperty("id").GetGuid(),
                buyerEvidence, merchantEvidence, review=verdict, adjustment=adjusted, closed, main, extra
            }));
        foreach(var row in rows)
            TestContext.WriteLine($"REPAIR_PROOF\t{quoteId}\t{changeId}\t{reportId}\t{opened.GetProperty("id").GetGuid()}\t{row.OrderKey}\t{row.PaymentKey}\t{row.RefundKey}\t{row.FundTransactionId}\t{visitFee}\t{laborRate}\t{laborMinutes}\t{actualMinutes}\t{partPrice}\t{partCount}\t{used}\t{extraPartCount}\t{usedExtra}\t{row.Paid}\t{row.Earned}\t{row.Amount}");

        var fullQuoteId=Guid.NewGuid();
        var fullKey=Guid.NewGuid();
        await Read(HttpMethod.Post,root+"/api/repair/quotes",Owner,quote with{quoteId=fullQuoteId});
        await pay(await Read(HttpMethod.Post,$"{root}/commerce/repair-quotes/{fullQuoteId}/checkout",buyer,
            checkout with{requestId=fullKey}),fullKey);
        var fullSeller=$"{root}/api/repair/orders/{fullKey}";
        await Read(HttpMethod.Post,fullSeller+"/start",Owner);
        var fullExtraKey=Guid.NewGuid();
        Guid? fullChangeId=null;
        if(applianceRepair)
        {
            var fullChange=await Read(HttpMethod.Post,fullSeller+"/change",Owner,
                new{partCount=1,note="现场确认排水线路需要另加一件同规格软管"});
            fullChangeId=fullChange.GetProperty("changeId").GetGuid();
            var fullExtra=await Read(HttpMethod.Post,$"{root}/commerce/repair-orders/{fullKey}/change-checkout",buyer,
                new{requestId=fullExtraKey,changeId=fullChangeId,expectedTotal=partPrice});
            await pay(fullExtra,fullExtraKey);
        }
        var fullRecorded=await Read(HttpMethod.Post,fullSeller+"/report",Owner,
            report with{quantities=new{visitDone=true,laborMinutes,partsUsed=partCount,extraPartsUsed=applianceRepair?1:0},
                note=applianceRepair?"室内机通电试机及排水测试通过，核对原单和加项软管各使用一件。":report.note});
        var fullReport=fullRecorded.GetProperty("reportId").GetGuid();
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
        if(applianceRepair)
        {
            var completeExtra=await db.QuerySingleAsync<ServiceTestPayment>("""
                SELECT o.ShopOrderKey AS OrderKey,p.PaymentKey,o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                    a.Amount AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
                FROM dbo.ShopOrder o JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
                LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id
                WHERE o.ShopOrderKey=@fullExtraKey AND o.OrderStatus=6 AND o.DeliveryStatus=2
                """,new{fullExtraKey});
            Assert.AreEqual(partPrice,completeExtra.Paid);
            Assert.AreEqual(partPrice,completeExtra.Earned);
            Assert.AreEqual(0m,completeExtra.Residual);
            Assert.IsNull(completeExtra.RefundKey);
            TestContext.WriteLine("APPLIANCE_COMPLETE\t"+JsonSerializer.Serialize(new
            {
                quoteId=fullQuoteId, changeId=fullChangeId, trial=fullRecorded, main=full, extra=completeExtra
            }));
        }
        TestContext.WriteLine($"REPAIR_COMPLETE\t{fullQuoteId}\t{fullKey}\t{full.PaymentKey}\t{fullReport}\t{total}");

        async Task AssertUnsettledAsync(string stage,decimal mainPrepaid,decimal extraPrepaid,bool jsonReportExpected)
        {
            var amounts=await db.QuerySingleAsync<(decimal MainPrepaid,decimal ExtraPrepaid,int RevenueRows,int RefundRows,bool HasReport)>("""
                SELECT p.PrepaidAmount, coalesce(c.PrepaidAmount,0),
                    (SELECT count(*)::int FROM dbo.AccountsReceivable WHERE ShopOrderId IN (p.Id,c.Id)),
                    (SELECT count(*)::int FROM dbo.RepairRefund WHERE OrderId IN (p.Id,c.Id)),
                    b.Report IS NOT NULL
                FROM dbo.ShopOrder p JOIN dbo.RepairOrder b ON b.OrderId=p.Id
                LEFT JOIN dbo.ShopOrder c ON c.Id=b.ChangeOrderId WHERE p.ShopOrderKey=@orderKey
                """,new{orderKey});
            Assert.AreEqual((mainPrepaid,extraPrepaid,0,0,jsonReportExpected),amounts,stage);
            TestContext.WriteLine($"APPLIANCE_HOLD\t{stage}\t{orderKey}\t{extraOrderKey}\t{amounts.MainPrepaid:F2}\t{amounts.ExtraPrepaid:F2}\t{amounts.RevenueRows}\t{amounts.RefundRows}");
        }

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
            if(applianceRepair) TestContext.WriteLine($"APPLIANCE_BLOCK\t{method}\t{path}\t{(int)response.StatusCode}");
        }
    }
}
