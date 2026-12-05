using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task FilterInstallationG06PostsDeliveryAndRefundsOnlyInstallation()
    {
        if(Environment.GetEnvironmentVariable("ESHOP_TEST_FILTER_ACCOUNTING")!="1")
            Assert.Inconclusive("Enable the isolated G06 accounting acceptance fixture.");
        return VerifyTradeAsync("G06",1);
    }

    private async Task VerifyFilterInstallationAccountingAsync(HttpClient api,NpgsqlConnection db,Uri gateway,long warehouseId,
        Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        const decimal filterPrice=49.90m;
        const decimal installPrice=70m;
        const string specification="滤网 FK-560";
        const string receiptSource="FilterInstallationReceipt";
        var proof=new MockOrderAccountingEvidence(this,api,db,gateway,wait,receiptSource);
        var buyer=Guid.NewGuid();
        var filter=await CreateStockedDraftAsync(api,"空调滤网",filterPrice,warehouseId,10);
        await Call(HttpMethod.Put,$"{root}/api/local-products/{filter}",Owner,new{category="G06Part",specification});
        await PublishPhysicalDraftAsync(api,"G06",filter,buyer,filterPrice);
        var install=(await Call(HttpMethod.Post,$"{root}/api/local-products/installation-drafts",Owner,
            new{productKey=Guid.NewGuid(),name="约定上门安装",price=installPrice,partProductId=filter})).GetProperty("id").GetInt64();
        await PublishPhysicalDraftAsync(api,"G06",install,buyer,installPrice);

        await RunAsync("normal",true,10);
        await RunAsync("missing-installation",false,9);
        Assert.AreEqual(2,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.FundTransaction WHERE SourceType=@receiptSource",new{receiptSource}));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.FundTransaction WHERE SourceType='Refund'"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund"));
        Assert.AreEqual(3,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.Voucher WHERE SourceType='SalesDelivery' AND Status=1"));
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.Voucher WHERE SourceType='Refund' AND Status=1"));

        async Task RunAsync(string label,bool completed,int before)
        {
            const string cartPath=root+"/commerce/cart";
            var cart=await Call(HttpMethod.Get,cartPath,buyer);
            foreach(var productId in new[]{(long)filter,install})
                cart=await Call(HttpMethod.Put,cartPath,buyer,new{productId,quantity=1,expectedRevision=cart.GetProperty("revision").GetInt64()});
            cart=await Call(HttpMethod.Put,cartPath+"/coupon",buyer,new{code="BOX10",expectedRevision=cart.GetProperty("revision").GetInt64()});
            var total=cart.GetProperty("total").GetDecimal();
            var order=Guid.NewGuid();
            var ordered=await Call(HttpMethod.Post,root+"/commerce/checkout",buyer,new{requestId=order,expectedTotal=total,
                revision=cart.GetProperty("revision").GetInt64(),expectedQuote=cart.GetProperty("quote").GetString(),
                shipping=new{recipient="隔离验收",phone="10000000000",address="隔离测试交付地址"}});
            var header=await db.QuerySingleAsync<long>("SELECT Id FROM dbo.ShopOrder WHERE ShopOrderKey=@order",new{order});
            var sold=(await db.QueryAsync<FilterAllocation>("""
                SELECT Id,ProductId,NetPaidAllocation AS Paid FROM dbo.ShopOrderItem WHERE ShopOrderId=@header
                """,new{header})).ToDictionary(line=>line.ProductId);
            var partLine=sold[filter];
            var installLine=sold[install];
            Assert.AreEqual(total,partLine.Paid+installLine.Paid);
            Assert.IsTrue(partLine.Paid<filterPrice && installLine.Paid<installPrice);
            var stockBefore=await StockAsync(db,filter);
            Assert.AreEqual((decimal)before,stockBefore.OnHand);
            await pay(ordered,order);
            var prepaid=await proof.ReadBookAsync(order,total);
            Assert.AreEqual(2,prepaid.Ledger.GetProperty("total").GetInt32());
            var stockPaid=await StockAsync(db,filter);
            Assert.AreEqual(new StockBalance(before-1,0,before-1,(before-1)*3),stockPaid);

            var sales=$"{root}/api/shop/orders/{header}";
            var delivery=await Call(HttpMethod.Post,sales+"/deliveries",Owner,Ship(partLine.Id,specification),key:$"{label}-filter-handover");
            var partDelivery=delivery.GetProperty("deliveryKey").GetGuid();
            var afterPart=await proof.ReadBookAsync(order,total);
            Assert.AreEqual(installLine.Paid,await PrepaidAsync(header));
            await CheckDeliveryAsync(partDelivery,partLine.Paid,3m);
            Assert.AreEqual(stockPaid,await StockAsync(db,filter));

            const string completion="完工单 G06-隔离";
            Guid? installDelivery=null;
            Guid? refund=null;
            if(completed)
            {
                await Call(HttpMethod.Post,sales+"/deliveries",Owner,Ship(installLine.Id,completion),HttpStatusCode.Conflict,"unconfirmed-installation");
                var proposed=await Call(HttpMethod.Post,$"{root}/api/local-products/orders/{order:D}/items/{installLine.Id}/consent",Owner,
                    new{specification=completion,reason="现场安装完成，请核对完工单"});
                var consent=proposed.GetProperty("id").GetGuid();
                await Call(HttpMethod.Post,$"{root}/commerce/orders/{order:D}/items/{installLine.Id}/consent/{consent:D}",buyer,new{accepted=true});
                var delivered=await Call(HttpMethod.Post,sales+"/deliveries",Owner,Ship(installLine.Id,completion,consent),key:"confirmed-installation");
                installDelivery=delivered.GetProperty("deliveryKey").GetGuid();
                await CheckDeliveryAsync(installDelivery.Value,installLine.Paid,0m);
            }
            else
            {
                var dispute=$"{root}/commerce/orders/{order:D}/dispute";
                var review=$"{root}/api/order-dispute-review/{order:D}";
                var opened=await Call(HttpMethod.Post,dispute,buyer,new{reason="滤网已签收，安装未执行"});
                Assert.AreEqual("open",opened.GetProperty("state").GetString());
                var blocked=await Call(HttpMethod.Post,sales+"/deliveries",Owner,Ship(installLine.Id,completion),HttpStatusCode.Conflict,"disputed-installation");
                StringAssert.Contains(blocked.GetProperty("detail").GetString(),"安装争议尚未处理完成");
                await Call(HttpMethod.Post,sales+"/complete",Owner,expected:HttpStatusCode.Conflict,key:"incomplete-order");
                Assert.AreEqual(installLine.Paid,await PrepaidAsync(header));
                Assert.IsTrue(JsonElement.DeepEquals(afterPart.Ledger,(await proof.ReadBookAsync(order,total)).Ledger));
                await VerifyGatewayRefundAsync(gateway,afterPart.Payment,order,0m);
                await proof.WriteAsync(label+"-frozen",new{opened,frozen=installLine.Paid,afterPart,stock=await StockAsync(db,filter)});

                await Call(HttpMethod.Post,dispute+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement="滤网已收，仍未上门安装"});
                await Call(HttpMethod.Post,$"{root}/api/order-disputes/{order:D}/evidence",Owner,
                    new{requestId=Guid.NewGuid(),statement="滤网已交付，安装尚未安排"});
                var lines=new[]{new{orderItemId=installLine.Id,quantity=1}};
                await Call(HttpMethod.Post,review+"/undelivered/quote",Viewer,new{lines},HttpStatusCode.Forbidden);
                await Call(HttpMethod.Post,review+"/undelivered/quote",Admin,new{lines=new[]{new{orderItemId=partLine.Id,quantity=1}}},HttpStatusCode.Conflict);
                var quoted=await Call(HttpMethod.Post,review+"/undelivered/quote",Admin,new{lines});
                Assert.AreEqual(installLine.Paid,quoted.GetProperty("amount").GetDecimal());
                var decision=new{reason="滤网交付有效，未完成安装按成交实付分摊退款",expectedAmount=installLine.Paid,lines};
                await Call(HttpMethod.Post,review+"/undelivered",Admin,decision with{expectedAmount=installPrice},HttpStatusCode.Conflict);
                var approved=await Call(HttpMethod.Post,review+"/undelivered",Admin,decision);
                refund=approved.GetProperty("refundKey").GetGuid();
                await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refund",new{refund})==1);
                var agreed=await Call(HttpMethod.Post,review+"/refund",Admin,new{refundKey=refund});
                Assert.AreEqual("closed",agreed.GetProperty("state").GetString());
                Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.InventoryLedger WHERE SourceId=@refund",new{refund}));
                var finalBeforeReplay=await proof.ReadBookAsync(order,total);
                var replay=await proof.ReplayRefundAsync(order);
                Assert.IsTrue(JsonElement.DeepEquals(finalBeforeReplay.Ledger,(await proof.ReadBookAsync(order,total)).Ledger));
                var refundDetail=await db.QuerySingleAsync<FilterRefundProof>("""
                    SELECT r.RefundKey,r.Amount,r.PrepaidAmount,r.FundTransactionId,i.OrderItemId,i.Quantity
                    FROM dbo.ShopRefund r JOIN dbo.UndeliveredRefundItem i ON i.RefundKey=r.RefundKey WHERE r.RefundKey=@refund
                    """,new{refund});
                Assert.AreEqual(installLine.Id,refundDetail.OrderItemId);
                Assert.AreEqual(installLine.Paid,refundDetail.Amount);
                Assert.AreEqual(installLine.Paid,refundDetail.PrepaidAmount);
                Assert.AreEqual(1m,refundDetail.Quantity);
                await proof.WriteAsync(label+"-refund",new{quoted,approved,agreed,refundDetail,replay});
            }

            await Call(HttpMethod.Post,sales+"/complete",Owner,key:$"{label}-finish-order");
            var final=await proof.ReadBookAsync(order,total);
            var entries=MockOrderAccountingEvidence.ReadLines(final.Ledger.GetProperty("items"));
            Assert.AreEqual(3,entries.Select(line=>line.VoucherKey).Distinct().Count());
            Assert.AreEqual(0m,entries.Where(line=>line.Account=="2203").Sum(line=>line.Debit-line.Credit));
            Assert.AreEqual(0m,await PrepaidAsync(header));
            var refundEntries=entries.Where(line=>line.Source=="Refund").ToArray();
            if(refund.HasValue)
            {
                Assert.AreEqual(2,refundEntries.Length);
                Assert.IsTrue(refundEntries.All(line=>line.SourceId==refund));
                Assert.AreEqual(installLine.Paid,refundEntries.Single(line=>line.Account=="2203").Debit);
                Assert.AreEqual(installLine.Paid,refundEntries.Single(line=>line.Account=="1012").Credit);
            }
            else Assert.AreEqual(0,refundEntries.Length);
            using var channel=new HttpClient{BaseAddress=gateway};
            var payment=await channel.GetFromJsonAsync<JsonElement>($"/api/payments/{final.Payment:D}",Ct);
            Assert.AreEqual(order,payment.GetProperty("orderKey").GetGuid());
            Assert.AreEqual(completed?0m:installLine.Paid,payment.GetProperty("refundedAmount").GetDecimal());
            var stockFinal=await StockAsync(db,filter);
            Assert.AreEqual(stockPaid,stockFinal);
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.InventoryLedger WHERE ProductId=@filter AND SourceType='SalesReturn'",new{filter}));
            var inventory=(await db.QueryAsync("""
                SELECT Id,SourceType,SourceId,Quantity,Amount FROM dbo.InventoryLedger WHERE ProductId=@filter ORDER BY Id
                """,new{filter})).ToArray();
            await proof.WriteAsync(label+"-order",new{ordered,partLine,installLine,partDelivery,installDelivery,refund,payment});
            await proof.WriteAsync(label+"-inventory",new{filter,warehouseId,stockBefore,stockPaid,stockFinal,inventory});
            await proof.WriteAsync(label+"-ledger",final.Ledger);
            await proof.SaveVouchersAsync(label,final);
        }

        async Task CheckDeliveryAsync(Guid delivery,decimal revenue,decimal cost)
        {
            var key=await db.QuerySingleAsync<Guid>("SELECT VoucherKey FROM dbo.Voucher WHERE SourceType='SalesDelivery' AND SourceId=@delivery AND Status=1",new{delivery});
            var voucher=await proof.ReadVoucherAsync(key);
            var lines=voucher.GetProperty("lines").EnumerateArray().ToArray();
            Assert.AreEqual(revenue,Sum("6001","credit"));
            Assert.AreEqual(revenue,Sum("2203","debit"));
            Assert.AreEqual(cost,Sum("6401","debit"));
            Assert.AreEqual(cost,Sum("1405","credit"));
            decimal Sum(string code,string amount)=>lines.Where(line=>line.GetProperty("accountCode").GetString()==code)
                .Sum(line=>line.GetProperty(amount).GetDecimal());
        }

        Task<decimal> PrepaidAsync(long header)=>db.ExecuteScalarAsync<decimal>("SELECT PrepaidAmount FROM dbo.ShopOrder WHERE Id=@header",new{header});
        object Ship(long id,string spec,Guid? consentId=null)=>new
        {
            warehouseId,lines=new[]{new{orderItemId=id,quantity=1,specification=spec,consentId}}
        };
        async Task<JsonElement> Call(HttpMethod method,string route,Guid actor,object? body=null,HttpStatusCode expected=HttpStatusCode.OK,string? key=null)
        {
            using var response=await SendAsync(api,method,route,actor,body,key);
            var text=await response.Content.ReadAsStringAsync(Ct);
            Assert.AreEqual(expected,response.StatusCode,$"{method} {route} {text}");
            return string.IsNullOrEmpty(text)?default:JsonSerializer.Deserialize<JsonElement>(text);
        }
    }

    private sealed record FilterAllocation(long Id,long ProductId,decimal Paid);
    private sealed record FilterRefundProof(Guid RefundKey,decimal Amount,decimal PrepaidAmount,long FundTransactionId,long OrderItemId,decimal Quantity);
}
