using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class InventoryVerificationTests
{
    public TestContext TestContext { get; set; } = null!;
    [TestMethod]
    public async Task PrintPageBindsDocumentAndVerifiesCodeWithoutWrites()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var (html, fields) = await Open(browser, "purchases", "purchases", 1);
        foreach (var text in new[] { "相机扫码核对", "照片核对", "data-verify-video", "aria-live=\"polite\"", "/lib/jsqr/jsQR.js" })
            Assert.Contains(text, html);
        foreach (var value in new[] { "jsh://inventory/v1/10/purchase/1", "jsh://inventory/v1/10/product/7" })
        {
            fields["Code"] = value;
            using var response = await Check(browser, "purchases", fields);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.CancellationToken));
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
            var result = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.CancellationToken))!;
            Assert.AreEqual(value, result["code"]!.GetValue<string>());
            Assert.AreEqual("PO-1", result["number"]!.GetValue<string>());
        }
        // The original protected page must be checked against freshly loaded details, not a cached label list.
        host.Backend.Commerce.PrintProductId = 999;
        using var changed = await Check(browser, "purchases", fields);
        Assert.AreEqual(HttpStatusCode.BadRequest, changed.StatusCode);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        Assert.AreEqual(5m, host.Backend.Commerce.OperationStock);
    }

    [TestMethod]
    public async Task CsrfWrongDocumentWrongShopChangedAccountAndTamperedContextAreRejected()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var (_, fields) = await Open(browser, "purchases", "purchases", 1);
        foreach (var value in new[] { "jsh://inventory/v1/10/purchase/2", "jsh://inventory/v1/20/product/7", "jsh://inventory/v1/10/product/999", "https://example.com", new string('x',257) })
        {
            fields["Code"] = value;
            using var invalid = await Check(browser, "purchases", fields);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        fields["Code"] = "jsh://inventory/v1/10/product/7";
        var noCsrf = new Dictionary<string,string>(fields); noCsrf.Remove("__RequestVerificationToken");
        using var forgery = await Check(browser, "purchases", noCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, forgery.StatusCode);
        using var wrongModule = await Check(browser, "receipts", fields);
        Assert.IsFalse(wrongModule.IsSuccessStatusCode);
        var wrongView = new Dictionary<string,string>(fields) { ["View"] = "receipts" };
        using var viewChanged = await Check(browser, "purchases", wrongView);
        Assert.IsFalse(viewChanged.IsSuccessStatusCode);
        host.Backend.RevokeShop = true;
        using var revoked = await Check(browser, "purchases", fields);
        Assert.AreEqual(HttpStatusCode.Forbidden, revoked.StatusCode);
        host.Backend.RevokeShop = false;
        using var bob = await browser.GetAsync("/__test/signin/bob");
        using var crossed = await Check(browser, "purchases", fields);
        Assert.IsFalse(crossed.IsSuccessStatusCode);
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
    }

    [TestMethod]
    public async Task ReceiptRequiresExactBatchAndPreservesInventory()
    {
        await using var host = await WorkspaceTestHost.StartAsync();
        using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/alice");
        var (_, fields) = await Open(browser, "receipts", "receipts", 2);
        fields["Code"] = $"jsh://inventory/v1/10/product/7?line={CommerceBackend.PrintReceiptLine:N}";
        using var matched = await Check(browser, "receipts", fields);
        Assert.AreEqual(HttpStatusCode.OK, matched.StatusCode, await matched.Content.ReadAsStringAsync(TestContext.CancellationToken));
        var result = JsonNode.Parse(await matched.Content.ReadAsStringAsync(TestContext.CancellationToken))!;
        Assert.Contains("B-26", result["description"]!.GetValue<string>());
        Assert.Contains("2027-11-01", result["description"]!.GetValue<string>());
        foreach (var value in new[] { "jsh://inventory/v1/10/product/7", $"jsh://inventory/v1/10/product/7?line={Guid.NewGuid():N}" })
        {
            fields["Code"] = value;
            using var missing = await Check(browser, "receipts", fields);
            Assert.AreEqual(HttpStatusCode.BadRequest, missing.StatusCode);
        }
        Assert.IsEmpty(host.Backend.Commerce.OperationWrites);
        Assert.AreEqual(5m, host.Backend.Commerce.OperationStock);
    }

    private async Task<(string Html, Dictionary<string,string> Fields)> Open(TestBrowser browser, string module, string view, long id)
    {
        using var page = await browser.GetAsync($"/operations/print/{module}?view={view}&id={id}");
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual(HttpStatusCode.OK, page.StatusCode, html);
        var form = Regex.Matches(html, "<form\\b[^>]*>.*?</form>", RegexOptions.Singleline).Select(m=>m.Value)
            .Single(f=>f.Contains($"action=\"/operations/print/{module}/verify\"", StringComparison.Ordinal));
        var fields = new Dictionary<string,string>();
        foreach (var key in new[] { "Token", "View", "__RequestVerificationToken" })
            fields[key] = Regex.Match(form, $"name=\"{key}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        Assert.IsGreaterThan(10, fields["Token"].Length);
        return (html, fields);
    }

    private static Task<HttpResponseMessage> Check(TestBrowser browser, string module, Dictionary<string,string> fields) =>
        browser.SendAsync(new(HttpMethod.Post, $"https://web.test/operations/print/{module}/verify") { Content = new FormUrlEncodedContent(fields) });
}
