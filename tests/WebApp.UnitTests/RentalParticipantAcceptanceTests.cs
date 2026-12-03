using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Commerce;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class RentalParticipantAcceptanceTests
{
    public TestContext TestContext {get;set;}=null!;

    [TestMethod]
    [DataRow(false,false,50000)]
    [DataRow(true,false,35000)]
    [DataRow(true,true,47000)]
    public async Task SeparateSessionsUploadConfirmAndRefund(bool disputed,bool withheldConfirmation,int refundCents)
    {
        var ct=TestContext.CancellationToken;
        var draft=Guid.Parse("4847e808-55de-42c9-b534-4b4ad6be3891");
        var key=Guid.NewGuid();
        var evidenceRoot=Environment.GetEnvironmentVariable("ESHOP_RENTAL_ACCEPTANCE_ROOT");
        var root=evidenceRoot??Path.Combine(Path.GetTempPath(),"eshop-rental-participant-tests");
        var backend=new WorkspaceBackend
        {
            RentalSampleDraft=new(draft,"S25",2,"一套活动音响租用（示例）",new()
            {
                ["scope"]="A-001 音响 1 台，麦克风 2 支，电源线 1 根。",
                ["rental_days"]="2",["rental_fee"]="300.00",["deposit"]="500.00",["handover"]=RentalSimulationTerms.Handover
            },1,new DateTime(2026,12,3),[])
        };
        await using var host=await WorkspaceTestHost.StartAsync(sharedBackend:backend,settings:new Dictionary<string,string?>
        {
            ["ServiceAgreementPreview:SigningSimulationDraft"]=draft.ToString("D"),
            ["ServiceAgreementPreview:RentalReceiptDirectory"]=root,
            ["ServiceAgreementPreview:RentalAccounts:ShopId"]="10",
            ["ServiceAgreementPreview:RentalAccounts:Customer"]="bob",
            ["ServiceAgreementPreview:RentalAccounts:Merchant"]="alice",
            ["ServiceAgreementPreview:RentalAccounts:Reviewer"]="rental-reviewer"
        });
        using var customer=host.Browser();
        using var merchant=host.Browser();
        using var reviewer=host.Browser();
        using var outsider=host.Browser();
        await Login(customer,"bob");
        await Login(merchant,"alice");
        await Login(reviewer,"rental-reviewer");
        await Login(outsider,"admin");
        var orderPath=$"/demo/rental-orders/{key:D}";
        var store=RentalSimulationStore.Open(host.App.Configuration,host.App.Environment)!;
        var actor=new RentalActor("bob",RentalRole.Customer);
        var caseFile=Path.Combine(root,$"{key:D}.json");
        var runLog=new List<object>();
        try
        {
            var list=await Page(customer,"/demo/rentals");
            Assert.Contains("/demo/rentals/audio",list);
            var detail=await Page(customer,"/demo/rentals/audio");
            Assert.Contains("30 分钟宽限",detail);
            var agreementPath=$"/operations/service-agreements/preview/{draft:D}?from=rental-preview";
            var preview=await Page(customer,agreementPath);
            Assert.Contains("开始模拟签署",preview);
            Assert.DoesNotContain("开始模拟签署",await Page(merchant,agreementPath));
            var copy=Regex.Match(preview,"<pre[^>]*data-agreement-text[^>]*>(.*?)</pre>",RegexOptions.Singleline).Groups[1].Value;
            Assert.Contains(RentalSimulationTerms.Supplement,copy);
            var agreement=new RentalSimulationAgreement(draft,backend.RentalSampleDraft.Title,"草稿 1 / 补充条款 2",copy,30000,50000);
            var signedAt=DateTimeOffset.UtcNow.ToString("O");
            var signature=new RentalSimulationSignature("留存说明演示 v1",signedAt,null,"手机号三要素（夹具）",signedAt,signedAt);
            await store.CreateAsync(key,10,actor.Subject,agreement,signature,ct);
            runLog.Add(new {Action="模拟签署夹具",Actor=actor.Subject});

            Assert.Contains("模拟付款",await Page(customer,orderPath));
            Assert.DoesNotContain("模拟付款",await Page(merchant,orderPath));
            await Action(merchant,RentalParticipantAction.Pay,HttpStatusCode.Forbidden);
            await Action(customer,RentalParticipantAction.Pay);
            await Action(merchant,RentalParticipantAction.OpenHandover);
            var handover=(await Read()).HandoverChecklist!.Id;
            await Action(merchant,RentalParticipantAction.UploadEvidence,checklist:handover,file:"merchant-handover.txt");
            await Action(merchant,RentalParticipantAction.ConfirmChecklist,HttpStatusCode.Conflict,handover);
            await Action(customer,RentalParticipantAction.UploadEvidence,checklist:handover,file:"customer-handover.txt");
            await Action(merchant,RentalParticipantAction.ConfirmChecklist,checklist:handover);
            Assert.AreEqual(RentalSimulationStage.Handover,(await Read()).Stage);
            await Action(customer,RentalParticipantAction.ConfirmChecklist,checklist:handover);
            Assert.AreEqual(RentalSimulationStage.Delivered,(await Read()).Stage);
            await Action(merchant,disputed?RentalParticipantAction.OpenIssueReturn:RentalParticipantAction.OpenReturn);
            var returned=(await Read()).ReturnChecklist!.Id;
            await Action(merchant,RentalParticipantAction.UploadEvidence,checklist:returned,file:"merchant-return.txt");
            if(disputed)
            {
                await Action(customer,RentalParticipantAction.RaiseDispute,checklist:returned,reason:"对新增损坏及维修费用有异议，申请查验。");
                Assert.Contains("押金已冻结",await Page(reviewer,orderPath));
                await Action(reviewer,RentalParticipantAction.AcknowledgeRefund,HttpStatusCode.Conflict);
                await Action(merchant,RentalParticipantAction.UploadRepairEvidence,checklist:returned,file:"repair-120.txt");
                await Action(reviewer,RentalParticipantAction.ResolveReview,HttpStatusCode.Conflict,returned,"等待客户提交归还凭据");
            }
            await Action(customer,RentalParticipantAction.UploadEvidence,checklist:returned,file:"customer-return.txt");
            await Action(customer,RentalParticipantAction.ConfirmChecklist,HttpStatusCode.Conflict,handover);
            await Action(merchant,RentalParticipantAction.ConfirmChecklist,checklist:returned);
            var pending=await Read();
            Assert.IsFalse(pending.Receipts.Any(x=>x.Type=="归还验收"||x.Type=="原路退款申请"));
            await Action(merchant,RentalParticipantAction.ConfirmChecklist,HttpStatusCode.Conflict,returned);
            await Action(merchant,RentalParticipantAction.ResolveReview,HttpStatusCode.Forbidden,returned,"尝试单方扣款");
            await Action(merchant,RentalParticipantAction.AcknowledgeRefund,HttpStatusCode.Forbidden);
            if(disputed)
            {
                if(!withheldConfirmation)await Action(customer,RentalParticipantAction.ConfirmChecklist,checklist:returned);
                var frozen=await Read();
                Assert.AreEqual(RentalSimulationStage.InReview,frozen.Stage);
                Assert.IsFalse(frozen.Receipts.Any(x=>x.Type=="原路退款申请"));
                foreach(var file in frozen.HandoverChecklist!.Evidence.Concat(frozen.ReturnChecklist!.Evidence))
                    await CheckFile(file);
                await Action(reviewer,withheldConfirmation?RentalParticipantAction.ResolveWithoutRepair:RentalParticipantAction.ResolveReview,
                    checklist:returned,reason:withheldConfirmation?"核对双方凭据，仍有一方未确认清单，现有证据无法确认损坏由此次租赁造成。":
                        "核对双方交出、归还附件及维修费用凭据，确认新增损坏。");
            }
            else
            {
                await Action(customer,RentalParticipantAction.ConfirmChecklist,checklist:returned);
            }
            var applied=await Read();
            Assert.AreEqual(RentalSimulationStage.RefundPending,applied.Stage);
            Assert.IsFalse(applied.Receipts.Any(x=>x.Type=="原路退款到账"));
            var payment=applied.Receipts.Single(x=>x.Type=="押金付款");
            var request=applied.Receipts.Single(x=>x.Type=="原路退款申请");
            Assert.AreEqual(payment.Number,request.RelatedReceipt);
            Assert.AreEqual(refundCents,request.AmountCents);
            await Action(reviewer,RentalParticipantAction.AcknowledgeRefund);
            await Action(reviewer,RentalParticipantAction.AcknowledgeRefund,HttpStatusCode.Conflict);
            var closed=await Read();
            Assert.AreEqual(RentalSimulationStage.Closed,closed.Stage);
            foreach(var checklist in new[]{closed.HandoverChecklist!,closed.ReturnChecklist!})
            {
                var expected=withheldConfirmation&&checklist.Id==returned?new[]{"alice"}:new[]{"alice","bob"};
                CollectionAssert.AreEquivalent(expected,checklist.ConfirmedBy);
                var confirmations=closed.Receipts.Where(x=>x.Type=="清单个人确认"&&x.ChecklistId==checklist.Id).ToArray();
                CollectionAssert.AreEquivalent(expected,confirmations.Select(x=>x.Actor).ToArray());
                foreach(var file in checklist.Evidence)
                    Assert.AreEqual(file.Sha256,Convert.ToHexString(SHA256.HashData(file.Bytes)));
            }
            using(var denied=await outsider.GetAsync(orderPath))
                Assert.AreEqual(HttpStatusCode.NotFound,denied.StatusCode);
            var ack=closed.Receipts.Single(x=>x.Type=="原路退款到账");
            Assert.AreEqual(refundCents,ack.AmountCents);
            Assert.AreEqual(payment.Number,ack.RelatedReceipt);
            Assert.AreEqual("rental-reviewer",ack.Actor);
            Assert.Contains("后台拦截记录",await Page(reviewer,orderPath));
            Assert.DoesNotContain("后台拦截记录",await Page(merchant,orderPath));
            TestContext.WriteLine($"{closed.Number} {caseFile} {ack.Number}");
            if(evidenceRoot is not null)
                await File.WriteAllTextAsync(Path.Combine(root,$"{key:D}.http.json"),
                    System.Text.Json.JsonSerializer.Serialize(runLog,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}),ct);
        }
        finally
        {
            if(evidenceRoot is null)File.Delete(caseFile);
        }

        async Task Login(TestBrowser browser,string subject)
        {
            using var response=await browser.GetAsync("/__test/signin/"+subject);
            Assert.AreEqual(HttpStatusCode.Redirect,response.StatusCode);
        }
        async Task<string> Page(TestBrowser browser,string path)
        {
            using var response=await browser.GetAsync(path);
            var page=WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,page);
            return page;
        }
        Task<RentalSimulationOrder> Read()=>store.GetParticipantOrderAsync(key,actor,ct);
        async Task CheckFile(RentalEvidence file)
        {
            var path=orderPath+$"/evidence/{file.Id:D}";
            using var response=await reviewer.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode);
            CollectionAssert.AreEqual(file.Bytes,await response.Content.ReadAsByteArrayAsync(ct));
            Assert.IsTrue(response.Headers.CacheControl?.NoStore);
            using var denied=await outsider.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.NotFound,denied.StatusCode);
        }
        async Task Action(TestBrowser browser,RentalParticipantAction action,HttpStatusCode expected=HttpStatusCode.Redirect,
            Guid? checklist=null,string? reason=null,string? file=null)
        {
            using var tokenResponse=await browser.GetAsync("/__test/token");
            var token=(await tokenResponse.Content.ReadFromJsonAsync<string>(ct))!;
            var revision=(await Read()).Receipts.Length;
            using var content=new MultipartFormDataContent();
            content.Add(new StringContent(token),"__RequestVerificationToken");
            content.Add(new StringContent(action.ToString()),"Action");
            content.Add(new StringContent(revision.ToString()),"Revision");
            if(checklist is {} id)content.Add(new StringContent(id.ToString("D")),"Checklist");
            if(reason is not null)content.Add(new StringContent(reason),"Reason");
            if(file is not null)
            {
                var evidenceText=file=="repair-120.txt"?"模拟维修单 A-001\n输入端口维修一项，费用 120 元。":
                    "合成交接凭据 A-001\n"+file;
                content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(evidenceText)),"Evidence",file);
            }
            using var post=new HttpRequestMessage(HttpMethod.Post,"https://web.test"+orderPath+"/actions"){Content=content};
            using var result=await browser.SendAsync(post);
            var body=await result.Content.ReadAsStringAsync(ct);
            Assert.AreEqual(expected,result.StatusCode,$"{action}: {body}");
            runLog.Add(new {Action=action.ToString(),Status=(int)result.StatusCode,Checklist=checklist,
                Actor=browser==customer?"bob":browser==merchant?"alice":"rental-reviewer",File=file});
        }
    }
}
