using System.Net;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Operations;

namespace eShop.WebApp.UnitTests;
[TestClass]
public sealed class BusinessOperationTests
{
    [TestMethod]
    public async Task ShopVoucherEntryRendersSharedEditorWithShopFields()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var signIn = await browser.GetAsync("/__test/signin/alice");
        var page = await Html(browser, "/operations/work/vouchers/new");
        Assert.Contains("data-voucher-counterpart", page);
        Assert.Contains("data-voucher-total-credit", page);
        Assert.Contains("name=\"body.lines.0.summary\"", page);
        Assert.Contains("action=\"/operations/work/vouchers/review\"", page);
        Assert.Contains("data-voucher-accounts", page);
        Assert.Contains("data-evidence-open", page);
        Assert.Contains("data-evidence-voucher-open", page);
        Assert.Contains("采用为摘要", page);
        Assert.DoesNotContain("银行账户</th>", page);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
    }

    [TestMethod]
    public async Task ShopVoucherEvidenceGoesThroughReviewAndOnlyWritesOnConfirmation()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var signIn = await browser.GetAsync("/__test/signin/alice");
        var entry = await Html(browser, "/operations/work/vouchers/new");
        var fields = Fields(entry, "/operations/work/vouchers/review");
        fields["body.voucherDate"] = Regex.Match(entry, "name=\"body.voucherDate\" value=\"([^\"]+)\"").Groups[1].Value;
        fields["body.lines.__count"] = "2";
        fields["body.lines.0.__present"] = fields["body.lines.1.__present"] = "true";
        fields["body.lines.0.accountCode"] = "1001";
        fields["body.lines.1.accountCode"] = "3101";
        fields["body.lines.0.summary"] = "隔离回单";
        fields["body.lines.0.debit"] = fields["body.lines.1.credit"] = "10";
        fields["body.lines.0.credit"] = fields["body.lines.1.debit"] = "";
        var key = Guid.NewGuid();
        var commonKey = Guid.NewGuid();
        fields["EvidenceUpload"] = $"{key}:1";
        using var body = new MultipartFormDataContent();
        foreach (var (name, value) in fields) body.Add(new StringContent(value), name);
        body.Add(new StringContent($"{commonKey}:{Guid.Empty}"), "EvidenceUpload");
        var data = "%PDF-test"u8.ToArray();
        body.Add(new ByteArrayContent(data), $"EvidenceUpload-{key}", "fixture.pdf");
        body.Add(new ByteArrayContent(data), $"EvidenceUpload-{commonKey}", "voucher.pdf");
        using var review = await browser.SendAsync(new(HttpMethod.Post, "https://web.test/operations/work/vouchers/review") { Content = body });
        var reviewHtml = WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.OK, review.StatusCode, Regex.Match(reviewHtml, "role=\"alert\"[^>]*>([^<]+)").Groups[1].Value);
        Assert.Contains("第 1 行 · fixture.pdf", reviewHtml);
        Assert.Contains("整张凭证 · voucher.pdf", reviewHtml);
        Assert.Contains("已核对，确认保存为草稿", reviewHtml);
        Assert.Contains(">保存草稿</button>", reviewHtml);
        Assert.DoesNotContain("确认@Action.Title", reviewHtml);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        var confirm = Fields(reviewHtml, "/operations/work/vouchers/execute");
        confirm["Confirmed"] = "true";
        using var result = await Post(browser, "/operations/work/vouchers/execute", confirm);
        Assert.AreEqual(HttpStatusCode.OK, result.StatusCode);
        var write = host.Backend.Commerce.OperationWrites.Single();
        Assert.AreEqual(10, write.Shop);
        var document = write.Body!["documents"]![0]!;
        Assert.AreEqual(key.ToString(), document["documentKey"]!.ToString());
        Assert.AreEqual(1, document["lineNo"]!.GetValue<int>());
        Assert.IsNull(write.Body["documents"]![1]!["lineNo"]);
        Assert.AreEqual(Convert.ToBase64String(data), document["data"]!.ToString());
        Assert.AreEqual("隔离回单", write.Body["lines"]![0]!["summary"]!.ToString());
        Assert.AreEqual(0m, write.Body["lines"]![0]!["credit"]!.GetValue<decimal>());
        Assert.AreEqual(0m, write.Body["lines"]![1]!["debit"]!.GetValue<decimal>());
    }

    [TestMethod]
    public void ProductReviewSwitchesMaterializeForNewProductsAndBindFalseWithoutLosingVariants(){
        var schema=WebOperationFields.Schema(typeof(WebCatalogEdit));
        var original=System.Text.Json.Nodes.JsonNode.Parse("""{"name":"茶","variants":{"allowsComments":true,"allowsRatings":true,"values":[],"combinations":[],"trialTerms":"原说明"}}""");
        var baseline=WebOperationFields.New(typeof(WebCatalogEdit),original);
        var form=new Microsoft.AspNetCore.Http.FormCollection(new Dictionary<string,Microsoft.Extensions.Primitives.StringValues>{
            ["body.name"]="茶",["body.price"]="10",["body.tags.__count"]="0",["body.variants.__enabled"]="true",
            ["body.variants.allowsComments"]="false",["body.variants.allowsRatings"]="false",
            ["body.variants.values.__count"]="0",["body.variants.combinations.__count"]="0",["body.variants.quantityPrices.__count"]="0",
            ["body.variants.trialTerms"]="原说明"});
        var value=WebOperationFields.Bind(schema,baseline,form);
        Assert.IsFalse(value["variants"]!["allowsComments"]!.GetValue<bool>());Assert.IsFalse(value["variants"]!["allowsRatings"]!.GetValue<bool>());
        Assert.AreEqual("原说明",value["variants"]!["trialTerms"]!.GetValue<string>());
        Assert.IsNotNull(WebOperationFields.New(typeof(WebCatalogEdit))["variants"]);
    }
    [TestMethod]
    public void BusinessFormsHaveKnownLabelsAndUseSharedBackendContracts(){
        IEnumerable<WebOperationField> Flatten(IEnumerable<WebOperationField> fields)=>fields.SelectMany(f=>new[]{f}.Concat(Flatten(f.Children)).Concat(f.Item is null?[]:Flatten([f.Item])));
        var unknown=WebOperationCatalog.Modules.SelectMany(m=>m.Actions).Where(a=>a.Body is not null).SelectMany(a=>Flatten(WebOperationFields.Schema(a.Body!))).Where(f=>!f.Hidden&&!WebOperationText.Known(f.Name)).Select(f=>f.Name).Distinct().OrderBy(x=>x).ToArray();
        Assert.IsEmpty(unknown,string.Join(", ",unknown));
        Assert.IsTrue(WebOperationCatalog.Modules.All(m=>m.Views.All(v=>(v.Path.StartsWith("api/",StringComparison.Ordinal)||v.Path.StartsWith("@api/",StringComparison.Ordinal))&&!v.Path.Contains("..",StringComparison.Ordinal))));
    }
    [TestMethod]
    public async Task InventoryReviewDoesNotWriteAndConfirmationIsIdempotentAndAccountBound(){
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var signIn=await browser.GetAsync("/__test/signin/alice");
        var html=await Html(browser,"/operations/work/inventory?action=adjust");Assert.Contains("本店青茶",html);Assert.DoesNotContain("shop-context-bar",html);
        var fields=Fields(html,"/operations/work/inventory/review");fields["body.warehouseId"]="1";fields["body.remark"]="核对后增加库存";fields["body.lines.__count"]="1";fields["body.lines.0.__present"]="true";fields["body.lines.0.productId"]="7";fields["body.lines.0.quantity"]="3";fields["body.lines.0.unitCost"]="1.5";
        using var noCsrf=await Post(browser,"/operations/work/inventory/review",new());Assert.AreEqual(HttpStatusCode.BadRequest,noCsrf.StatusCode);
        using var review=await Post(browser,"/operations/work/inventory/review",fields);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode);Assert.HasCount(0,host.Backend.Commerce.OperationWrites);Assert.AreEqual(5,host.Backend.Commerce.OperationStock);
        var confirm=Fields(WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync()),"/operations/work/inventory/execute");
        using var missing=await Post(browser,"/operations/work/inventory/execute",confirm);Assert.AreEqual(HttpStatusCode.BadRequest,missing.StatusCode);
        confirm["Confirmed"]="true";host.Backend.Commerce.LoseNextOperationResponse=true;
        using var lost=await Post(browser,"/operations/work/inventory/execute",confirm);Assert.AreEqual(HttpStatusCode.ServiceUnavailable,lost.StatusCode);Assert.HasCount(1,host.Backend.Commerce.OperationWrites);
        using var retry=await Post(browser,"/operations/work/inventory/execute",confirm);Assert.AreEqual(HttpStatusCode.OK,retry.StatusCode);Assert.HasCount(1,host.Backend.Commerce.OperationWrites);Assert.AreEqual(8,host.Backend.Commerce.OperationStock);
        using var bob=await browser.GetAsync("/__test/signin/bob");using var selected=await browser.SelectAsync("operations","20");using var crossed=await Post(browser,"/operations/work/inventory/execute",confirm);Assert.IsFalse(crossed.IsSuccessStatusCode);Assert.HasCount(1,host.Backend.Commerce.OperationWrites);
    }
    [TestMethod]
    public async Task ProtectedVersionAndCurrentWriteModeCannotBeOverriddenByTheForm(){
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var signIn=await browser.GetAsync("/__test/signin/alice");
        var html=await Html(browser,"/operations/work/purchases?view=purchases&id=1&action=edit");var fields=Fields(html,"/operations/work/purchases/review");
        foreach(var key in new[]{"body.supplierId","body.warehouseId","body.orderDate","body.expectedDate","body.remark","body.lines.__count","body.lines.0.__present","body.lines.0.productId","body.lines.0.quantity","body.lines.0.unitPrice","body.lines.0.taxRate","body.lines.0.discountAmount","body.lines.0.expectedDate"}){var match=Regex.Match(html,"name=\""+Regex.Escape(key)+"\"[^>]*value=\"([^\"]*)\"");fields[key]=match.Success?match.Groups[1].Value:"";}
        fields["body.warehouseId"]="1";fields["body.supplierId"]="2";fields["body.rowVersion"]="999";using var review=await Post(browser,"/operations/work/purchases/review",fields);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode);
        var confirm=Fields(WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync()),"/operations/work/purchases/execute");confirm["Confirmed"]="true";host.Backend.WriteMode=2;
        using var paused=await Post(browser,"/operations/work/purchases/execute",confirm);Assert.AreEqual(HttpStatusCode.Forbidden,paused.StatusCode);Assert.HasCount(0,host.Backend.Commerce.OperationWrites);
        host.Backend.WriteMode=0;using var result=await Post(browser,"/operations/work/purchases/execute",confirm);Assert.AreEqual(HttpStatusCode.OK,result.StatusCode);Assert.AreEqual(3,host.Backend.Commerce.OperationWrites.Single().Body!["rowVersion"]!.GetValue<int>());
    }
    [TestMethod]
    public async Task InvalidFormPreservesInputAndNonIdempotentLostResponseCannotDuplicate(){
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/alice");
        var fields=Fields(await Html(browser,"/operations/work/inventory?action=adjust"),"/operations/work/inventory/review");
        fields["body.warehouseId"]="1";fields["body.remark"]="保留我的核对说明";fields["body.lines.__count"]="1";fields["body.lines.0.__present"]="true";fields["body.lines.0.productId"]="7";fields["body.lines.0.quantity"]="bad amount";
        using var invalid=await Post(browser,"/operations/work/inventory/review",fields);Assert.AreEqual(HttpStatusCode.BadRequest,invalid.StatusCode,await invalid.Content.ReadAsStringAsync());var html=WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync());Assert.Contains("保留我的核对说明",html);Assert.Contains("重新核对",html);Assert.HasCount(0,host.Backend.Commerce.OperationWrites);
        var complete=Fields(await Html(browser,"/operations/work/orders?view=orders&id=1&action=complete"),"/operations/work/orders/review");
        using var review=await Post(browser,"/operations/work/orders/review",complete);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode);
        var confirm=Fields(WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync()),"/operations/work/orders/execute");confirm["Confirmed"]="true";host.Backend.Commerce.LoseNextOperationResponse=true;
        using var lost=await Post(browser,"/operations/work/orders/execute",confirm);Assert.AreEqual(HttpStatusCode.ServiceUnavailable,lost.StatusCode);
        using var retry=await Post(browser,"/operations/work/orders/execute",confirm);Assert.AreEqual(HttpStatusCode.Conflict,retry.StatusCode);Assert.HasCount(1,host.Backend.Commerce.OperationWrites);
    }
    [TestMethod]
    public async Task PosQuoteBindsRealShiftAndCloseProtectsSummaryRevisionAndReportsDownload(){
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/alice");
        var fields=Fields(await Html(browser,"/operations/work/pos?view=session&id=2&action=sale"),"/operations/work/pos/review");
        fields["body.shiftId"]="11";fields["body.lines.__count"]="1";fields["body.lines.0.__present"]="true";fields["body.lines.0.productId"]="7";fields["body.lines.0.quantity"]="3";fields["body.tender.provider"]="Manual";fields["body.tender.method"]="Cash";fields["body.tender.received"]="6";fields["body.redeemPoints"]="0";
        using var review=await Post(browser,"/operations/work/pos/review",fields);Assert.AreEqual(HttpStatusCode.OK,review.StatusCode,await review.Content.ReadAsStringAsync());Assert.AreEqual(1,host.Backend.Commerce.OperationQuotes);Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        var confirm=Fields(WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync()),"/operations/work/pos/execute");confirm["Confirmed"]="true";using var paid=await Post(browser,"/operations/work/pos/execute",confirm);Assert.AreEqual(HttpStatusCode.OK,paid.StatusCode);
        var sale=host.Backend.Commerce.OperationWrites.Single();Assert.AreEqual(6,sale.Body!["expectedAmount"]!.GetValue<int>());Assert.AreEqual(10,sale.Body["scope"]!["shopId"]!.GetValue<int>());
        var close=Fields(await Html(browser,"/operations/work/pos-shifts?view=shift&shiftId=11&action=close"),"/operations/work/pos-shifts/review");close["body.countedCash"]="106";close["body.expectedRevision"]="spoof";
        using var closeReview=await Post(browser,"/operations/work/pos-shifts/review",close);Assert.AreEqual(HttpStatusCode.OK,closeReview.StatusCode);var closed=Fields(WebUtility.HtmlDecode(await closeReview.Content.ReadAsStringAsync()),"/operations/work/pos-shifts/execute");closed["Confirmed"]="true";
        using var closeResult=await Post(browser,"/operations/work/pos-shifts/execute",closed);Assert.AreEqual(HttpStatusCode.OK,closeResult.StatusCode);Assert.AreEqual("shift-summary-v3",host.Backend.Commerce.OperationWrites.Last().Body!["expectedRevision"]!.ToString());Assert.AreEqual("api/shop/pos/shifts/11/close",host.Backend.Commerce.OperationWrites.Last().Path);
        using var export=await browser.GetAsync("/operations/work/reports/file/export?view=trial&year=2026&month=11&format=csv");Assert.AreEqual(HttpStatusCode.OK,export.StatusCode);Assert.AreEqual("text/csv",export.Content.Headers.ContentType!.MediaType);Assert.Contains("no-store",export.Headers.CacheControl!.ToString());
    }
    [TestMethod]
    public async Task ContextualAiRequiresExplicitRequestAndCannotFollowAccountChange(){
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();using var login=await browser.GetAsync("/__test/signin/alice");
        var html=await Html(browser,"/operations/work/opening?view=scan");Assert.Contains("data-guidance-open",html);Assert.Contains("operation-ai-cost",html);Assert.IsEmpty(host.Backend.Commerce.BusinessGuidanceQuestions);
        var fields=Fields(html,"/operations/guidance");fields["Scene"]="review";fields["Question"]="期初还要核对哪些实际资金？";
        using var answer=await Post(browser,"/operations/guidance",fields);Assert.AreEqual(HttpStatusCode.OK,answer.StatusCode);Assert.HasCount(1,host.Backend.Commerce.BusinessGuidanceQuestions);Assert.AreEqual("review",host.Backend.Commerce.BusinessGuidanceQuestions[0].GetProperty("field").GetString());Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        using var changed=await browser.GetAsync("/__test/signin/bob");using var crossed=await Post(browser,"/operations/guidance",fields);Assert.IsFalse(crossed.IsSuccessStatusCode);Assert.HasCount(1,host.Backend.Commerce.BusinessGuidanceQuestions);
    }
    [TestMethod]
    public async Task VoucherEntryGuidanceRequiresExplicitRequestAndNeverWritesAVoucher()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var html = await Html(browser, "/operations/work/vouchers/new");
        Assert.Contains("AI 凭证录入建议", html);
        Assert.IsEmpty(host.Backend.Commerce.BusinessGuidanceQuestions);
        var fields = Fields(html, "/operations/guidance");
        fields["Scene"] = "voucher-entry";
        fields["PostingDate"] = "2026-12-02";
        fields["Question"] = "个人账户转入公司公户1000元，计划买电脑";
        using var answer = await Post(browser, "/operations/guidance", fields);
        Assert.AreEqual(HttpStatusCode.OK, answer.StatusCode);
        using var response = System.Text.Json.JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        Assert.Contains("出资还是借款", response.RootElement.GetProperty("answer").GetProperty("questions")[0].GetString()!);
        Assert.AreEqual("voucher-entry", host.Backend.Commerce.BusinessGuidanceQuestions.Single().GetProperty("field").GetString());
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        using var switched = await browser.GetAsync("/__test/signin/bob");
        using var crossed = await Post(browser, "/operations/guidance", fields);
        Assert.IsFalse(crossed.IsSuccessStatusCode);
        Assert.HasCount(1, host.Backend.Commerce.BusinessGuidanceQuestions);
    }
    private static async Task<string> Html(TestBrowser browser,string path){using var page=await browser.GetAsync(path);Assert.AreEqual(HttpStatusCode.OK,page.StatusCode);return WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());}
    private static Dictionary<string,string> Fields(string html,string action){var form=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline).Select(m=>m.Value).Single(f=>f.Contains("action=\""+action+"\""));var fields=new Dictionary<string,string>();foreach(var key in new[]{"Token","__RequestVerificationToken"})fields[key]=Regex.Match(form,"name=\""+key+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;return fields;}
    private static Task<HttpResponseMessage> Post(TestBrowser browser,string path,Dictionary<string,string> fields)=>browser.SendAsync(new(HttpMethod.Post,"https://web.test"+path){Content=new FormUrlEncodedContent(fields)});
}
