using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class PosWorkspaceTests
{
    public TestContext TestContext {get;set;}=null!;
    [TestMethod]
    public async Task WorkspaceLoadsShopProductsAndProtectsQuoteContextWithoutPosting()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var fields = await Open(browser,TestContext.CancellationToken);
        fields["Query"] = "TEA-7";
        using var products = await Post(browser,"products",fields);
        Assert.AreEqual(HttpStatusCode.OK,products.StatusCode);
        Assert.Contains("TEA-7",await products.Content.ReadAsStringAsync(TestContext.CancellationToken));
        fields["body.shiftId"]="999"; fields["body.scope.shopId"]="20"; fields["body.expectedAmount"]="0.01";
        using var quote = await Post(browser,"quote",fields);
        var result=JsonNode.Parse(await quote.Content.ReadAsStringAsync(TestContext.CancellationToken))!;
        Assert.AreEqual(HttpStatusCode.OK,quote.StatusCode,result.ToJsonString());
        Assert.AreEqual(6,result["quote"]!["amount"]!.GetValue<int>());
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        Assert.AreEqual(5m,host.Backend.Commerce.OperationStock);
        Assert.Contains("no-store",quote.Headers.CacheControl!.ToString());
    }

    [TestMethod]
    public async Task ConfirmationAndLostReplyReuseOriginalRequestAndRestoreIsReadOnly()
    {
        await using var host=await WorkspaceTestHost.StartAsync(); using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice"); var fields=await Open(browser,TestContext.CancellationToken);
        using var preview=await Post(browser,"quote",fields);
        var token=JsonNode.Parse(await preview.Content.ReadAsStringAsync(TestContext.CancellationToken))!["token"]!.GetValue<string>();
        fields["Token"]=token;
        using var restore=await Post(browser,"restore",fields); Assert.AreEqual(HttpStatusCode.OK,restore.StatusCode);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        using var unconfirmed=await Post(browser,"execute",fields); Assert.AreEqual(HttpStatusCode.BadRequest,unconfirmed.StatusCode);
        fields["Confirmed"]="true"; host.Backend.Commerce.LoseNextOperationResponse=true;
        using var lost=await Post(browser,"execute",fields); Assert.AreEqual(HttpStatusCode.ServiceUnavailable,lost.StatusCode);
        using var retry=await Post(browser,"execute",fields); Assert.AreEqual(HttpStatusCode.OK,retry.StatusCode);
        using var repeated=await Post(browser,"execute",fields); Assert.AreEqual(HttpStatusCode.OK,repeated.StatusCode);
        var write=host.Backend.Commerce.OperationWrites.Single();
        Assert.AreEqual("api/shop/pos/sales",write.Path);
        Assert.AreEqual(11,write.Body!["shiftId"]!.GetValue<int>());
        Assert.AreEqual(10,write.Body["scope"]!["shopId"]!.GetValue<int>());
        Assert.AreEqual(6,write.Body["expectedAmount"]!.GetValue<int>());
    }

    [TestMethod]
    public async Task AccountPermissionCsrfAndClosedShiftCannotUseStaleWorkspace()
    {
        await using var host=await WorkspaceTestHost.StartAsync(); using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice"); var fields=await Open(browser,TestContext.CancellationToken);
        var invalid=new Dictionary<string,string>(fields); invalid.Remove("__RequestVerificationToken");
        using var csrf=await Post(browser,"quote",invalid); Assert.AreEqual(HttpStatusCode.BadRequest,csrf.StatusCode);
        host.Backend.Commerce.PosShiftClosed=true;
        using var closed=await Post(browser,"quote",fields); Assert.IsFalse(closed.IsSuccessStatusCode);
        host.Backend.Commerce.PosShiftClosed=false; host.Backend.WriteMode=2;
        using var readonlySale=await Post(browser,"quote",fields); Assert.AreEqual(HttpStatusCode.Forbidden,readonlySale.StatusCode);
        host.Backend.WriteMode=0; host.Backend.RevokeShop=true;
        using var revoked=await Post(browser,"quote",fields); Assert.AreEqual(HttpStatusCode.Forbidden,revoked.StatusCode);
        host.Backend.RevokeShop=false;
        using var bob=await browser.GetAsync("/__test/signin/bob");
        using var crossed=await Post(browser,"quote",fields); Assert.IsFalse(crossed.IsSuccessStatusCode);
        fields["Query"]="*";
        using var crossedRead=await Post(browser,"products",fields); Assert.IsFalse(crossedRead.IsSuccessStatusCode);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
    }

    [TestMethod]
    public async Task NoOpenShiftCannotCreateSaleTokenAndSandboxTenderIsRejected()
    {
        await using var host=await WorkspaceTestHost.StartAsync(); using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice"); var fields=await Open(browser,TestContext.CancellationToken);
        fields["body.tender.provider"]="Sandbox";
        using var sandbox=await Post(browser,"quote",fields); Assert.AreEqual(HttpStatusCode.BadRequest,sandbox.StatusCode);
        host.Backend.Commerce.PosShiftClosed=true;
        using var page=await browser.GetAsync("/operations/work/pos");
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.Contains("尚未开班",html); Assert.DoesNotContain("name=\"SaleToken\" value=\"Cf",html);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
    }

    [TestMethod]
    public async Task DurableBackendRejectionAllowsCorrectionWithNewKeyButNeverPostsDuringQuote()
    {
        await using var host=await WorkspaceTestHost.StartAsync(); using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice"); var fields=await Open(browser,TestContext.CancellationToken);
        using var preview=await Post(browser,"quote",fields);
        fields["Token"]=JsonNode.Parse(await preview.Content.ReadAsStringAsync(TestContext.CancellationToken))!["token"]!.GetValue<string>();
        fields["Confirmed"]="true";host.Backend.Commerce.RejectNextPosSale=true;
        using var rejected=await Post(browser,"execute",fields);
        Assert.AreEqual(HttpStatusCode.Conflict,rejected.StatusCode);
        var rejection=JsonNode.Parse(await rejected.Content.ReadAsStringAsync(TestContext.CancellationToken))!;
        Assert.AreEqual("rejected",rejection["outcome"]!.GetValue<string>());
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        fields["Token"]=rejection["editToken"]!.GetValue<string>();
        using var corrected=await Post(browser,"quote",fields);
        Assert.AreEqual(HttpStatusCode.OK,corrected.StatusCode);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        fields["Token"]=JsonNode.Parse(await corrected.Content.ReadAsStringAsync(TestContext.CancellationToken))!["token"]!.GetValue<string>();
        using var posted=await Post(browser,"execute",fields);
        Assert.AreEqual(HttpStatusCode.OK,posted.StatusCode);Assert.HasCount(1,host.Backend.Commerce.OperationWrites);
    }

    [TestMethod]
    public async Task SlowBackendStillRendersLoadedWorkspaceAndReadOnlyScannerRejectsInvalidInput()
    {
        await using var host=await WorkspaceTestHost.StartAsync(); using var browser=host.Browser();
        host.Backend.Commerce.PosReadDelayMilliseconds=40;
        using var login=await browser.GetAsync("/__test/signin/alice"); var fields=await Open(browser,TestContext.CancellationToken);
        fields["Query"]=new string('x',129);
        using var query=await Post(browser,"products",fields);Assert.AreEqual(HttpStatusCode.BadRequest,query.StatusCode);
        fields["ScanId"]=Guid.NewGuid().ToString();fields["ProductId"]="7";fields["Elapsed"]="61";
        using var scan=await Post(browser,"scan-check",fields);Assert.AreEqual(HttpStatusCode.BadRequest,scan.StatusCode);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
    }

    private static async Task<Dictionary<string,string>> Open(TestBrowser browser,CancellationToken cancellationToken)
    {
        using var page=await browser.GetAsync("/operations/work/pos");
        var html=WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(cancellationToken));
        Assert.AreEqual(HttpStatusCode.OK,page.StatusCode,html);
        foreach(var item in new[]{"data-pos-workspace","本店青茶","班次与交接","本单","body.tender.received"})Assert.Contains(item,html);
        string Value(string name)=>Regex.Match(html,"name=\""+Regex.Escape(name)+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        return new(){["Token"]=Value("SaleToken"),["ContextToken"]=Value("ContextToken"),["__RequestVerificationToken"]=Value("__RequestVerificationToken"),
            ["body.lines.__count"]="1",["body.lines.0.__present"]="true",["body.lines.0.productId"]="7",["body.lines.0.quantity"]="3",
            ["body.tender.provider"]="Manual",["body.tender.method"]="Cash",["body.tender.received"]="6",["body.redeemPoints"]="0"};
    }
    private static Task<HttpResponseMessage> Post(TestBrowser browser,string path,Dictionary<string,string> fields)=>
        browser.SendAsync(new(HttpMethod.Post,"https://web.test/operations/pos/"+path){Content=new FormUrlEncodedContent(fields)});
}
