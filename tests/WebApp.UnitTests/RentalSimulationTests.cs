using System.Net;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class RentalSimulationTests
{
    [TestMethod]
    [DataRow(false,50000)]
    [DataRow(true,35000)]
    public async Task ReturnRefundUsesOriginalDepositAfterAcceptanceOrReview(bool disputed,int expectedRefund)
    {
        var ct=TestContext.CancellationToken;
        var key=Guid.NewGuid();
        var root=Path.Combine(Path.GetTempPath(),"eshop-rental-simulation-tests");
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["ServiceAgreementPreview:SigningSimulationDraft"]=key.ToString("D"),
            ["ServiceAgreementPreview:RentalReceiptDirectory"]=root
        });
        var store=RentalSimulationStore.Open(builder.Configuration,builder.Environment)!;
        var agreement=new RentalSimulationAgreement(key,"测试音响","草稿 1 / 补充条款 2",RentalSimulationTerms.Supplement,30000,50000);
        var signature=new RentalSimulationSignature("v1","已读",null,"手机号","已核验","已签署");
        try
        {
            var order=await store.CreateAsync(key,10,"member",agreement,signature,ct);
            var retry=await store.CreateAsync(key,10,"member",agreement,signature,ct);
            Assert.HasCount(4,retry.Receipts);
            Assert.AreEqual(order.Receipts[3],retry.Receipts[3]);
            var forbidden=await Assert.ThrowsExactlyAsync<WebWorkspaceException>(()=>store.GetAsync(key,10,"other",ct));
            Assert.AreEqual(HttpStatusCode.NotFound,forbidden.Status);
            await Reject(RentalSimulationAction.Deliver);
            await Advance(RentalSimulationAction.Pay);
            await Reject(RentalSimulationAction.Pay,4);
            await Advance(RentalSimulationAction.Deliver);
            await Advance(disputed?RentalSimulationAction.ReturnWithIssue:RentalSimulationAction.ReturnNormally);
            if(disputed)
            {
                await Reject(RentalSimulationAction.AcceptReturn);
                await Advance(RentalSimulationAction.OpenReview);
                Assert.AreEqual(RentalSimulationStage.InReview,order.Stage);
                Assert.IsFalse(order.Receipts.Any(r=>r.Type.StartsWith("原路退款",StringComparison.Ordinal)));
                await Reject(RentalSimulationAction.AcknowledgeRefund);
                await Advance(RentalSimulationAction.ResolveReview);
                Assert.AreEqual(15000,Receipt("复核决定").AmountCents);
                Assert.AreEqual(Receipt("复核依据").Number,Receipt("复核决定").RelatedReceipt);
            }
            else
            {
                await Advance(RentalSimulationAction.AcceptReturn);
            }
            Assert.AreEqual(RentalSimulationStage.RefundPending,order.Stage);
            var request=Receipt("原路退款申请");
            var deposit=Receipt("押金付款");
            Assert.AreEqual(deposit.Number,request.RelatedReceipt);
            Assert.AreEqual(expectedRefund,request.AmountCents);
            var trigger=Receipt(disputed?"复核决定":"归还验收");
            Assert.IsTrue(request.RecordedAt>=trigger.RecordedAt&&request.RecordedAt-trigger.RecordedAt<=TimeSpan.FromHours(24));
            await Advance(RentalSimulationAction.AcknowledgeRefund);
            await Reject(RentalSimulationAction.AcknowledgeRefund);
            var persisted=await store.GetAsync(key,10,"member",ct);
            Assert.AreEqual(RentalSimulationStage.Closed,persisted.Stage);
            Assert.AreEqual(agreement.Text,persisted.Agreement.Text);
            CollectionAssert.AreEqual(order.Receipts,persisted.Receipts);
            Assert.AreEqual(deposit.Number,Receipt("原路退款到账").RelatedReceipt);
            Assert.AreEqual(expectedRefund,Receipt("原路退款到账").AmountCents);

            async Task Advance(RentalSimulationAction action)=>order=await store.ApplyAsync(key,10,"member",order.Receipts.Length,action,ct);
            async Task Reject(RentalSimulationAction action,int? revision=null)
            {
                var rejected=await Assert.ThrowsExactlyAsync<WebWorkspaceException>(
                    ()=>store.ApplyAsync(key,10,"member",revision??order.Receipts.Length,action,ct));
                Assert.AreEqual(HttpStatusCode.Conflict,rejected.Status);
                CollectionAssert.AreEqual(order.Receipts,(await store.GetAsync(key,10,"member",ct)).Receipts);
            }
            RentalSimulationReceipt Receipt(string type)=>order.Receipts.Single(r=>r.Type==type);
        }
        finally{File.Delete(Path.Combine(root,$"{key:D}.json"));}
    }

    [TestMethod]
    [DataRow(0,0)]
    [DataRow(30,0)]
    [DataRow(31,3000)]
    [DataRow(90,3000)]
    [DataRow(91,6000)]
    public void LateFeeRoundsOnlyTimeOutsideGrace(int minutes,int expected)=>
        Assert.AreEqual(expected,RentalSimulationTerms.CalculateLateFee(RentalSimulationTerms.Due.AddMinutes(minutes)));

    public TestContext TestContext {get;set;}=null!;
}
