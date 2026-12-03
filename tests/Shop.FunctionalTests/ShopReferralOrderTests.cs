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
    private async Task VerifyReferralOrdersAsync(string category,HttpClient api,NpgsqlConnection db,IConfiguration settings,Uri gateway,
        Random random,CleaningTestClock clock,Func<JsonElement,Guid,Task> pay,Func<Func<Task<bool>>,Task> wait)
    {
        const string root="/api/hosted-shops/1";
        var worker=Guid.NewGuid();
        var buyer=Guid.NewGuid();
        var party=Guid.NewGuid();
        var outsider=Guid.NewGuid();
        var lease=category=="S11";
        await db.ExecuteAsync("INSERT INTO dbo.ShopStaff(GlobalPersonId,Role) VALUES(@worker,'Viewer')",new{worker});

        if(lease)
        {
            await VerifyRevokedAuthorization();
            await VerifyIntent();
        }
        await VerifyFormal();
        await VerifyUnfulfilled();

        async Task VerifyRevokedAuthorization()
        {
            var offer=await StartOfferAsync(100m,900m);
            var orderKey=Guid.NewGuid();
            var checkout=await Read(HttpMethod.Post,OfferPath(offer.QuoteKey)+"/checkout",buyer,new{requestId=orderKey,expectedAmount=100m});
            Assert.AreEqual(100m,checkout.GetProperty("total").GetDecimal());
            await Read(HttpMethod.Delete,OfferPath(offer.QuoteKey)+"/authorization",party);
            await Expect(HttpMethod.Post,OfferPath(offer.QuoteKey)+"/checkout",buyer,HttpStatusCode.Conflict,
                new{requestId=Guid.NewGuid(),expectedAmount=100m});
            Assert.AreEqual(4,await db.ExecuteScalarAsync<int>("SELECT OrderStatus FROM dbo.ShopOrder WHERE ShopOrderKey=@orderKey",
                new{orderKey}));
            var view=await Read(HttpMethod.Get,OfferPath(offer.QuoteKey),buyer);
            Assert.AreEqual("Voided",view.GetProperty("payments")[0].GetProperty("state").GetString());
            Assert.AreEqual(0m,view.GetProperty("payments")[0].GetProperty("paidAmount").GetDecimal());
            TestContext.WriteLine($"REFERRAL_REVOKED\t{category}\t{offer.QuoteKey}\t{orderKey}");
        }

        async Task VerifyIntent()
        {
            var offer=await StartOfferAsync(100m,900m);
            var basis=await BuyBaseAsync(offer,true);
            clock.Set(clock.GetUtcNow().AddMinutes(3));
            var reference=$"INTENT-{Guid.NewGuid():N}";
            var submitted=await SubmitAsync(offer,basis.Key,"Intent",reference,"仅为仓库意向，不构成正式租赁合同。");
            await ConfirmBothAsync(basis.Key,submitted);
            await Read(HttpMethod.Get,ReviewEvidencePath(basis.Key,submitted.Key),Admin);
            await Expect(HttpMethod.Post,ReviewEvidencePath(basis.Key,submitted.Key)+"/verify",Admin,HttpStatusCode.Conflict,
                new{digest=submitted.Digest,reviewNote="只有意向书，不满足正式合同条件"});
            await RejectResultAsync(basis.Key,submitted.Key,900);
            var dispute=await OpenReferralDisputeAsync(basis.Key,"只签意向书，核对基础引荐和佣金条件");
            await RejectResultAsync(basis.Key,submitted.Key,900);
            var decision=await Read(HttpMethod.Post,ReviewPath(basis.Key)+"/resolve",Admin,
                new{retain=true,reason="引荐服务已验收；意向书未触发成交条件"});
            Assert.AreEqual(100m,decision.GetProperty("recognizedAmount").GetDecimal());
            Assert.AreEqual(0m,decision.GetProperty("approvedRefund").GetDecimal());
            await AssertNoResultAsync(offer.QuoteKey);
            await RejectResultAsync(basis.Key,submitted.Key,900);
            var funds=await ReadPaymentAsync(basis.Key);
            Assert.AreEqual(100m,funds.Paid);
            Assert.AreEqual(100m,funds.Earned);
            await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,basis.Key,0);
            TestContext.WriteLine($"REFERRAL_INTENT\t{category}\t{offer.QuoteKey}\t{basis.Key}\t{funds.PaymentKey}\t{basis.ProofKey}\t{submitted.Key}\t{submitted.Digest}\t{dispute}\t100.00\t900.00\t0.00");
        }

        async Task VerifyFormal()
        {
            var baseFee=RandomPrice(random,6400,16820);
            var resultFee=RandomPrice(random,49200,118680);
            var offer=await StartOfferAsync(baseFee,resultFee);
            var basis=await BuyBaseAsync(offer,true);
            clock.Set(clock.GetUtcNow().AddMinutes(random.Next(4,10)));
            var kind=lease?"ExecutedLease":"ExecutedSupply";
            var contract=$"FORMAL-{random.Next(1000,9000)}-{Guid.NewGuid():N}";
            var content=lease?"隔离成交凭据：双方已签署约定仓库的正式租赁合同。":"隔离成交凭据：供需双方已签署正式采购合同。";
            var submitted=await SubmitAsync(offer,basis.Key,kind,contract,content,negativeChecks:true);
            var verification=new{digest=submitted.Digest,reviewNote="核验书面合同、标的、双方、签约时间及原引荐记录"};
            await RejectResultAsync(basis.Key,submitted.Key,resultFee);
            await Expect(HttpMethod.Post,ReviewEvidencePath(basis.Key,submitted.Key)+"/verify",Admin,HttpStatusCode.Conflict,verification);
            await ExpectPrivateReadDenied(ReviewEvidencePath(basis.Key,submitted.Key),Admin);
            await ConfirmBothAsync(basis.Key,submitted);
            await Expect(HttpMethod.Post,ReviewEvidencePath(basis.Key,submitted.Key)+"/verify",Admin,HttpStatusCode.Conflict,verification);
            var inspected=await Read(HttpMethod.Get,ReviewEvidencePath(basis.Key,submitted.Key),Admin);
            Assert.AreEqual(content,inspected.GetProperty("text").GetString());
            var eligible=await Read(HttpMethod.Post,ReviewEvidencePath(basis.Key,submitted.Key)+"/verify",Admin,verification);
            Assert.AreEqual(resultFee,eligible.GetProperty("eligibleFee").GetDecimal());
            await AssertNoResultAsync(offer.QuoteKey);

            var dispute=await OpenReferralDisputeAsync(basis.Key,"请独立复核已经提交的成交证据");
            Assert.IsTrue((await Read(HttpMethod.Get,OfferPath(offer.QuoteKey),buyer)).GetProperty("feeFrozen").GetBoolean());
            await RejectResultAsync(basis.Key,submitted.Key,resultFee);
            await Expect(HttpMethod.Post,$"{root}/api/order-dispute-review/{basis.Key}/decision",Admin,HttpStatusCode.Conflict,
                new{reason="不可跳过引荐复核",refundAmount=0});
            await AssertNoResultAsync(offer.QuoteKey);
            var decision=await Read(HttpMethod.Post,ReviewPath(basis.Key)+"/resolve",Admin,
                new{retain=true,reason="基础服务已验收，成交证据继续沿用已核验事件"});
            Assert.AreEqual(baseFee,decision.GetProperty("recognizedAmount").GetDecimal());
            Assert.IsFalse((await Read(HttpMethod.Get,OfferPath(offer.QuoteKey),buyer)).GetProperty("feeFrozen").GetBoolean());
            await AssertNoResultAsync(offer.QuoteKey);

            var resultKey=Guid.NewGuid();
            var result=new{requestId=resultKey,evidenceKey=submitted.Key,expectedAmount=resultFee};
            var checkout=OrderPath(basis.Key)+"/result-checkout";
            await Expect(HttpMethod.Post,checkout,buyer,HttpStatusCode.Conflict,result with{expectedAmount=resultFee-0.01m});
            await Expect(HttpMethod.Post,checkout,buyer,HttpStatusCode.Conflict,result with{evidenceKey=Guid.NewGuid()});
            var resultOrder=await Read(HttpMethod.Post,checkout,buyer,result);
            await Read(HttpMethod.Post,checkout,buyer,result);
            await RejectResultAsync(basis.Key,submitted.Key,resultFee);
            Assert.AreEqual(resultFee,resultOrder.GetProperty("total").GetDecimal());
            Assert.AreEqual(0m,(await ReadPaymentAsync(resultKey)).Earned);
            await Expect(HttpMethod.Post,OrderPath(resultKey)+"/settle",buyer,HttpStatusCode.Conflict);
            await pay(resultOrder,resultKey);

            var basisFunds=await ReadPaymentAsync(basis.Key);
            Assert.AreEqual(baseFee,basisFunds.Paid);
            Assert.AreEqual(baseFee,basisFunds.Earned);
            if(lease)
            {
                var recognized=await Read(HttpMethod.Post,OrderPath(resultKey)+"/settle",buyer);
                Assert.AreEqual(resultFee,recognized.GetProperty("recognizedAmount").GetDecimal());
                var funds=await ReadPaymentAsync(resultKey);
                Assert.AreEqual(resultFee,funds.Paid);
                Assert.AreEqual(resultFee,funds.Earned);
                await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,resultKey,0);
                TestContext.WriteLine($"REFERRAL_FORMAL\t{category}\t{offer.QuoteKey}\t{basis.Key}\t{basisFunds.PaymentKey}\t{basis.ProofKey}\t{submitted.Key}\t{submitted.Digest}\t{dispute}\t{resultKey}\t{funds.PaymentKey}\t{baseFee:F2}\t{resultFee:F2}\t{funds.Earned:F2}");

                var duplicateOffer=await StartOfferAsync(baseFee,resultFee,offer.Subject);
                var alias=await BuyBaseAsync(duplicateOffer,true);
                clock.Set(clock.GetUtcNow().AddMinutes(2));
                var duplicate=await SubmitAsync(duplicateOffer,alias.Key,kind,contract.ToLowerInvariant()+" ","改名副本："+content);
                await ConfirmBothAsync(alias.Key,duplicate);
                await Read(HttpMethod.Get,ReviewEvidencePath(alias.Key,duplicate.Key),Admin);
                await Expect(HttpMethod.Post,ReviewEvidencePath(alias.Key,duplicate.Key)+"/verify",Admin,HttpStatusCode.Conflict,
                    verification with{digest=duplicate.Digest});
                await RejectResultAsync(alias.Key,duplicate.Key,resultFee);
                await AssertNoResultAsync(duplicateOffer.QuoteKey);
                var aliasFunds=await ReadPaymentAsync(alias.Key);
                TestContext.WriteLine($"REFERRAL_DUPLICATE\t{category}\t{duplicateOffer.QuoteKey}\t{alias.Key}\t{aliasFunds.PaymentKey}\t{alias.ProofKey}\t{duplicate.Key}\t{submitted.Key}\t{baseFee:F2}\t{resultFee:F2}");
            }
            else
            {
                var resultDispute=await OpenReferralDisputeAsync(resultKey,"结果凭据仍有争议，请退回已付结果费");
                await Expect(HttpMethod.Post,OrderPath(resultKey)+"/settle",buyer,HttpStatusCode.Conflict);
                Assert.AreEqual(0m,(await ReadPaymentAsync(resultKey)).Earned);
                var refund=await RefundAsync(resultKey,resultFee,"复核后撤销本笔结果收费");
                TestContext.WriteLine($"REFERRAL_RESULT_REFUND\t{category}\t{offer.QuoteKey}\t{basis.Key}\t{basisFunds.PaymentKey}\t{basis.ProofKey}\t{submitted.Key}\t{submitted.Digest}\t{dispute}\t{resultKey}\t{refund.PaymentKey}\t{resultDispute}\t{refund.RefundKey}\t{refund.FundTransactionId}\t{baseFee:F2}\t{resultFee:F2}");
            }
        }

        async Task VerifyUnfulfilled()
        {
            var baseFee=RandomPrice(random,5700,13340);
            var undecidedFee=RandomPrice(random,52100,114000);
            var offer=await StartOfferAsync(baseFee,undecidedFee);
            var basis=await BuyBaseAsync(offer,false);
            await Expect(HttpMethod.Post,OrderPath(basis.Key)+"/settle",buyer,HttpStatusCode.Conflict);
            var dispute=await OpenReferralDisputeAsync(basis.Key,"引荐期限内未收到有效的服务交付凭据");
            await Expect(HttpMethod.Post,ReviewPath(basis.Key)+"/resolve",Admin,HttpStatusCode.Conflict,
                new{retain=false,reason="须等引荐期限届满"});
            clock.Set(offer.BaseDue.AddSeconds(1));
            await Expect(HttpMethod.Post,ReviewPath(basis.Key)+"/resolve",Admin,HttpStatusCode.Conflict,
                new{retain=true,reason="缺乏已验收的基础服务"});
            var refunded=await RefundAsync(basis.Key,baseFee,"引荐期限已过且基础服务未验收");
            await AssertNoResultAsync(offer.QuoteKey);
            TestContext.WriteLine($"REFERRAL_BASE_REFUND\t{category}\t{offer.QuoteKey}\t{basis.Key}\t{refunded.PaymentKey}\t{dispute}\t{refunded.RefundKey}\t{refunded.FundTransactionId}\t{baseFee:F2}\t{undecidedFee:F2}");
        }

        async Task<ReferralTestOffer> StartOfferAsync(decimal baseFee,decimal resultFee,string? subject=null)
        {
            var now=clock.GetUtcNow();
            var offer=new ReferralTestOffer(Guid.NewGuid(),subject??$"SITE-{random.Next(1000,9999)}",baseFee,resultFee,now.AddMinutes(70));
            var quote=new{offer.QuoteKey,category,buyer,counterparty=party,worker,subjectReference=offer.Subject,
                scope=lease?"隔离仓库编号的授权引荐":"隔离供需对接",offer.BaseFee,offer.ResultFee,baseDueAt=offer.BaseDue,
                resultUntil=offer.BaseDue.AddHours(2)};
            await Read(HttpMethod.Post,root+"/api/referral-quotes",Owner,quote);
            var path=OfferPath(offer.QuoteKey);
            var grant=await Read(HttpMethod.Get,path+"/authorization",party);
            Assert.IsFalse(grant.TryGetProperty("resultFee",out _));
            Assert.AreEqual(offer.Subject,grant.GetProperty("subjectReference").GetString());
            var approval=new{expectedBaseFee=baseFee,expectedResultFee=resultFee};
            await Expect(HttpMethod.Post,path+"/approve",buyer,HttpStatusCode.Conflict,approval);
            await Expect(HttpMethod.Post,path+"/authorization",buyer,HttpStatusCode.NotFound);
            await Read(HttpMethod.Post,path+"/authorization",party);
            await Expect(HttpMethod.Post,path+"/approve",buyer,HttpStatusCode.Conflict,approval with{expectedResultFee=resultFee+0.01m});
            await Read(HttpMethod.Post,path+"/approve",buyer,approval);
            return offer;
        }

        async Task<(Guid Key,Guid? ProofKey)> BuyBaseAsync(ReferralTestOffer offer,bool accept)
        {
            var key=Guid.NewGuid();
            var checkout=new{requestId=key,expectedAmount=offer.BaseFee};
            var path=OfferPath(offer.QuoteKey)+"/checkout";
            await Expect(HttpMethod.Post,path,buyer,HttpStatusCode.Conflict,checkout with{expectedAmount=offer.BaseFee+offer.ResultFee});
            var order=await Read(HttpMethod.Post,path,buyer,checkout);
            Assert.AreEqual(offer.BaseFee,order.GetProperty("total").GetDecimal());
            await pay(order,key);
            if(!accept) return (key,null);
            var proof=new{statement="已交付经授权的引荐与联系记录"};
            await Expect(HttpMethod.Post,OrderPath(key)+"/proof",Owner,HttpStatusCode.NotFound,proof);
            var recorded=await Read(HttpMethod.Post,OrderPath(key)+"/proof",worker,proof);
            var proofKey=recorded.GetProperty("proofKey").GetGuid();
            await Read(HttpMethod.Post,$"{OrderPath(key)}/proof/{proofKey}/accept",buyer);
            await Read(HttpMethod.Post,OrderPath(key)+"/settle",buyer);
            return (key,proofKey);
        }

        async Task<(Guid Key,string Digest)> SubmitAsync(ReferralTestOffer offer,Guid key,string kind,string contract,string content,
            bool negativeChecks=false)
        {
            var evidenceKey=Guid.NewGuid();
            var input=new{evidenceKey,kind,counterparty=party,subjectReference=offer.Subject,contractReference=contract,
                executedAt=clock.GetUtcNow(),file=new{format="text/plain",text=content}};
            var path=OrderPath(key)+"/evidence";
            if(negativeChecks)
            {
                await Expect(HttpMethod.Post,path,worker,HttpStatusCode.Conflict,input with{counterparty=outsider});
                await Expect(HttpMethod.Post,path,worker,HttpStatusCode.Conflict,input with{subjectReference="WRONG-SITE"});
                await Expect(HttpMethod.Post,path,worker,HttpStatusCode.BadRequest,input with{executedAt=clock.GetUtcNow().AddMinutes(1)});
            }
            var quoted=await Read(HttpMethod.Post,path,worker,input);
            await ExpectPrivateReadDenied($"{path}/{evidenceKey}",Owner);
            return (evidenceKey,quoted.GetProperty("digest").GetString()!);
        }

        async Task ConfirmBothAsync(Guid key,(Guid Key,string Digest) evidence)
        {
            var read=$"{OrderPath(key)}/evidence/{evidence.Key}";
            var confirm=read+"/confirm";
            var body=new{digest=evidence.Digest};
            await Expect(HttpMethod.Post,confirm,buyer,HttpStatusCode.Conflict,body);
            await Expect(HttpMethod.Post,confirm,worker,HttpStatusCode.NotFound,body);
            foreach(var actor in new[]{buyer,party})
            {
                var asset=await Read(HttpMethod.Get,read,actor);
                Assert.AreEqual(evidence.Digest,asset.GetProperty("digest").GetString());
                await Read(HttpMethod.Post,confirm,actor,body);
            }
        }

        async Task<Guid> OpenReferralDisputeAsync(Guid key,string reason)
        {
            var customer=$"{root}/commerce/orders/{key}/dispute";
            var opened=await Read(HttpMethod.Post,customer,buyer,new{reason});
            await Read(HttpMethod.Post,customer+"/evidence",buyer,new{requestId=Guid.NewGuid(),statement=reason});
            await Read(HttpMethod.Post,$"{root}/api/order-disputes/{key}/evidence",Owner,
                new{requestId=Guid.NewGuid(),statement="提交引荐交接和签约凭据供独立复核"});
            return opened.GetProperty("id").GetGuid();
        }

        async Task<ServiceTestPayment> RefundAsync(Guid key,decimal fee,string reason)
        {
            var review=ReviewPath(key)+"/resolve";
            var input=new{retain=false,reason};
            settings["Payments:Gateway:BaseUrl"]=FreeLoopbackUri().AbsoluteUri;
            var decision=await Read(HttpMethod.Post,review,Admin,input);
            var refundKey=decision.GetProperty("refundKey").GetGuid();
            Assert.AreEqual(fee,decision.GetProperty("approvedRefund").GetDecimal());
            Assert.AreEqual(0m,decision.GetProperty("refundedAmount").GetDecimal());
            var refundPath=$"{root}/api/order-dispute-review/{key}/refund";
            await Expect(HttpMethod.Post,refundPath,Admin,HttpStatusCode.Conflict,new{refundKey});
            settings["Payments:Gateway:BaseUrl"]=gateway.AbsoluteUri;
            await db.ExecuteAsync("UPDATE dbo.ReferralRefund SET NextAttempt=clock_timestamp() WHERE RefundKey=@refundKey",new{refundKey});
            Assert.AreEqual(refundKey,(await Read(HttpMethod.Post,review,Admin,input)).GetProperty("refundKey").GetGuid());
            await wait(async()=>await db.ExecuteScalarAsync<int>("SELECT count(*)::int FROM dbo.ShopRefund WHERE RefundKey=@refundKey",new{refundKey})==1);
            var funds=await ReadPaymentAsync(key);
            Assert.AreEqual(fee,funds.Paid);
            Assert.AreEqual(0m,funds.Earned);
            Assert.AreEqual(0m,funds.Residual);
            Assert.AreEqual(fee,funds.Amount);
            Assert.AreEqual(refundKey,funds.RefundKey);
            await VerifyGatewayRefundAsync(gateway,funds.PaymentKey,key,fee);
            Assert.AreEqual("closed",(await Read(HttpMethod.Post,refundPath,Admin,new{refundKey})).GetProperty("state").GetString());
            return funds;
        }

        Task<ServiceTestPayment> ReadPaymentAsync(Guid key)=>db.QuerySingleAsync<ServiceTestPayment>("""
            SELECT o.ShopOrderKey AS OrderKey,coalesce(p.PaymentKey,'00000000-0000-0000-0000-000000000000'::uuid) AS PaymentKey,
                o.ConfirmedPaidAmount AS Paid,o.PrepaidAmount AS Residual,
                coalesce(a.Amount,0) AS Earned,r.RefundKey,r.Amount,r.FundTransactionId
            FROM dbo.ShopOrder o LEFT JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
            LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id
            LEFT JOIN dbo.ShopRefund r ON r.ShopOrderId=o.Id WHERE o.ShopOrderKey=@key
            """,new{key});

        async Task AssertNoResultAsync(Guid quoteKey)
        {
            Assert.AreEqual(0,await db.ExecuteScalarAsync<int>("""
                SELECT count(*)::int FROM dbo.ReferralPayment WHERE QuoteKey=@quoteKey AND Kind='Result'
                """,new{quoteKey}));
            Assert.HasCount(1,(await Read(HttpMethod.Get,OfferPath(quoteKey),buyer)).GetProperty("payments").EnumerateArray().ToArray());
        }

        Task RejectResultAsync(Guid key,Guid evidenceKey,decimal expectedAmount)=>
            Expect(HttpMethod.Post,OrderPath(key)+"/result-checkout",buyer,HttpStatusCode.Conflict,
                new{requestId=Guid.NewGuid(),evidenceKey,expectedAmount});

        static string OfferPath(Guid key)=>$"/api/hosted-shops/1/commerce/referral-quotes/{key}";
        static string OrderPath(Guid key)=>$"/api/hosted-shops/1/commerce/referral-orders/{key}";
        static string ReviewPath(Guid key)=>$"/api/hosted-shops/1/api/referral-review/{key}";
        static string ReviewEvidencePath(Guid key,Guid evidenceKey)=>$"{ReviewPath(key)}/evidence/{evidenceKey}";

        async Task<JsonElement> Read(HttpMethod method,string path,Guid actor,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }

        async Task Expect(HttpMethod method,string path,Guid actor,HttpStatusCode status,object? body=null)
        {
            using var response=await SendAsync(api,method,path,actor,body);
            Assert.AreEqual(status,response.StatusCode,$"{path} {await response.Content.ReadAsStringAsync(Ct)}");
        }

        async Task ExpectPrivateReadDenied(string path,Guid actor)
        {
            using var response=await SendAsync(api,HttpMethod.Get,path,actor,null);
            Assert.IsTrue(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
        }
    }

    private sealed record ReferralTestOffer(Guid QuoteKey,string Subject,decimal BaseFee,decimal ResultFee,DateTimeOffset BaseDue);
}
