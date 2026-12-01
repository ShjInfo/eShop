using System.Net;
using System.Text.RegularExpressions;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Commerce;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace eShop.WebApp.UnitTests;

[TestClass]
public sealed class StoreCommerceTests
{
    [TestMethod]
    public async Task DelayedIdentityStillShowsAuthenticatedProductReviewForm()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await SignIn(browser,shop:20);
        host.Backend.WorkspaceLoadDelay=TimeSpan.FromMilliseconds(50);
        var html=await Html(browser,"/store/10/product/7");
        Assert.Contains("/messages/contact/shop/10",html);
        Assert.Contains("name=\"Review.Token\"",html);
        Assert.Contains("保存评价",html);
        Assert.DoesNotContain("登录后评论",html);
        Assert.AreEqual(20,(await browser.ContextAsync()).BrowseShop?.Id);
    }

    [TestMethod]
    public async Task ProductReviewFormUsesProductShopKeepsContextAndSeparatesAccountDrafts()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await SignIn(browser,shop:20);
        const string path="/store/10/product/7";
        var html=await Html(browser,path);Assert.Contains("和店主聊聊",html);Assert.Contains("/messages/contact/shop/10",html);
        var fields=Fields(html,"product-review");fields["Review.Comment"]="<script>我的评论</script>";fields["Review.Rating"]="5";
        using var saved=await Post(browser,path,fields);Assert.AreEqual(HttpStatusCode.OK,saved.StatusCode);
        var result=await saved.Content.ReadAsStringAsync();Assert.Contains("评价已保存",WebUtility.HtmlDecode(result));Assert.Contains("&lt;script&gt;",result);
        Assert.AreEqual(5,host.Backend.Commerce.ProductReviewWrites[("alice",10)].Rating);
        Assert.AreEqual(20,(await browser.ContextAsync()).BrowseShop?.Id);
        using var login=await browser.GetAsync("/__test/signin/bob");
        var bobFields=Fields(await Html(browser,path),"product-review");Assert.AreEqual("",bobFields.GetValueOrDefault("Review.Comment", ""));
        fields["Review.Comment"]="伪造旧账号表单";
        using var stale=await Post(browser,path,fields);Assert.AreNotEqual(HttpStatusCode.InternalServerError,stale.StatusCode);
        Assert.IsFalse(host.Backend.Commerce.ProductReviewWrites.ContainsKey(("bob",10)));
    }
    [TestMethod]
    public async Task GuestsCanReadReviewsAndDisabledPolicyRemovesWritingControls()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        host.Backend.Commerce.ProductReviewWrites[("alice",10)]=new("公开商品评价",4);
        var html=await Html(browser,"/store/10/product/7");Assert.Contains("公开商品评价",html);Assert.Contains("登录后评论和评分",html);Assert.Contains("和店主聊聊",html);Assert.DoesNotContain("name=\"Review.Token\"",html);
        await SignIn(browser,shop:10);host.Backend.Commerce.ProductRatingsEnabled=false;
        html=await Html(browser,"/store/10/product/7");Assert.DoesNotContain("name=\"Review.Rating\"",html);Assert.Contains("保存评价",html);
        host.Backend.Commerce.ProductCommentsEnabled=false;
        html=await Html(browser,"/store/10/product/7");Assert.Contains("店主暂未开放评论",html);Assert.DoesNotContain("保存评价",html);Assert.Contains("公开商品评价",html);
    }
    [TestMethod]
    public async Task ProductLayoutAndMyConsumptionStayInSelectedShop()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await SignIn(browser,shop:10);
        var detail=await Html(browser,"/store/10/product/7");Assert.Contains("data-product-gallery",detail);Assert.Contains("型号与规格",detail);Assert.Contains("data-product-detail-close",detail);Assert.DoesNotContain("/map/shops/10/design-public/logo",detail);Assert.DoesNotContain("workspace-header",detail);
        var cart=await Html(browser,"/cart");Assert.Contains("data-cart-step",cart);Assert.Contains("本店小计",cart);Assert.Contains("退店",cart);Assert.Contains("data-cart-shop=\"10\"",cart);Assert.DoesNotContain("data-cart-shop=\"20\"",cart);
        Assert.DoesNotContain("cart.CurrencyCode",cart);Assert.Contains("12.50 CNY / 件",cart);
        var points=await Html(browser,"/profile/points");Assert.AreEqual("101",Regex.Match(points,"<p class=\"store-price\">(\\d+)").Groups[1].Value);
        using var other=await browser.SelectAsync("browse","20");points=await Html(browser,"/profile/points");Assert.AreEqual("202",Regex.Match(points,"<p class=\"store-price\">(\\d+)").Groups[1].Value);
        Assert.IsTrue(host.Backend.Commerce.Calls.Any(c=>c.Shop==10&&c.Path.EndsWith("commerce/points")));
        Assert.IsTrue(host.Backend.Commerce.Calls.Any(c=>c.Shop==20&&c.Path.EndsWith("commerce/points")));
    }
    public TestContext TestContext { get; set; } = null!;
    [TestMethod]
    public async Task CartInMyFollowsPlatformOrCurrentStoreAndLeavingPreservesAllStores()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        var platform=await Html(browser,"/cart");Assert.Contains("data-cart-shop=\"10\"",platform);Assert.Contains("data-cart-shop=\"20\"",platform);
        host.Backend.Commerce.Calls.Clear();using var enter=await browser.SelectAsync("browse","20","/cart");
        var local=await Html(browser,"/cart");Assert.DoesNotContain("data-cart-shop=\"10\"",local);Assert.Contains("data-cart-shop=\"20\"",local);
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(call=>call.Shop==10&&call.Path=="commerce/cart"));
        using var leave=await browser.SelectAsync("browse","","/cart");platform=await Html(browser,"/cart");
        Assert.Contains("data-cart-shop=\"10\"",platform);Assert.Contains("data-cart-shop=\"20\"",platform);
        Assert.HasCount(1,host.Backend.Commerce.Cart("alice",10).Items);Assert.HasCount(1,host.Backend.Commerce.Cart("alice",20).Items);
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(call=>call.Method!="GET"));
    }
    [TestMethod]
    public async Task CartImagesUseTheirOwnShopWithoutRequiringOrChangingBrowseShop()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");host.Backend.Commerce.ServeProductImages=true;
        Assert.IsNull((await browser.ContextAsync()).BrowseShop);
        var html=await Html(browser,"/cart");Assert.Contains("/store/10/image/7",html);Assert.Contains("/store/20/image/7",html);
        foreach(var shop in new[]{10,20})
        {
            using var image=await browser.GetAsync($"/store/{shop}/image/7");Assert.AreEqual(HttpStatusCode.OK,image.StatusCode);
            Assert.AreEqual("image/png",image.Content.Headers.ContentType?.MediaType);
            CollectionAssert.AreEqual(new byte[]{137,80,78,71,13,10,26,10},await image.Content.ReadAsByteArrayAsync());
            Assert.IsTrue(host.Backend.Commerce.ProductImageRequests.Contains((shop,"?includeUnpublished=false")));
        }
        Assert.IsNull((await browser.ContextAsync()).BrowseShop);
        using var selected=await browser.SelectAsync("browse","10");
        using var otherImage=await browser.GetAsync("/store/20/image/7");Assert.AreEqual(HttpStatusCode.OK,otherImage.StatusCode);
        Assert.AreEqual(10,(await browser.ContextAsync()).BrowseShop?.Id);
    }
    [TestMethod]
    public async Task CartImagesKeepAuthenticationAndActiveShopChecksAndMissingImageFallback()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var guest=await browser.GetAsync("/store/10/image/7");Assert.AreNotEqual(HttpStatusCode.OK,guest.StatusCode);
        using var login=await browser.GetAsync("/__test/signin/alice");
        using var missing=await browser.GetAsync("/store/10/image/7");Assert.AreEqual(HttpStatusCode.Redirect,missing.StatusCode);
        Assert.AreEqual("/images/store-placeholder.svg",missing.Headers.Location?.OriginalString);
        host.Backend.Commerce.ServeProductImages=true;
        using var stopped=await browser.GetAsync("/store/30/image/7");Assert.AreEqual(HttpStatusCode.Conflict,stopped.StatusCode);
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(call=>call.Shop==30&&call.Path.EndsWith("/pic")));
    }
    [TestMethod]
    public async Task GroupedCartEditsOnlyItsMerchantAndKeepsBrowsingContext()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");var html=await Html(browser,"/cart");
        using var selected=await browser.SelectAsync("browse","10","/cart");
        var merchantForm=Regex.Matches(html,"<form\\b[^>]*>.*?</form>",RegexOptions.Singleline).Select(match=>match.Value).Single(form=>form.Contains("/store/20/cart?returnUrl="));
        var fields=Fields(merchantForm,"store-cart");fields["Input.Action"]="update:0";fields["Input.Quantities[0]"]="6";
        var previous=host.Backend.Commerce.Cart("alice",10);
        using var updated=await Post(browser,"/store/20/cart?returnUrl=%2Fcart",fields);
        Assert.AreEqual(HttpStatusCode.Redirect,updated.StatusCode);Assert.AreEqual("/cart",updated.Headers.Location?.AbsolutePath);
        Assert.AreEqual(6,host.Backend.Commerce.Cart("alice",20).Items.Single().Quantity);
        Assert.AreEqual(previous,host.Backend.Commerce.Cart("alice",10));
        Assert.AreEqual(10,(await browser.ContextAsync()).BrowseShop?.Id);
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(call=>call.Shop==10&&call.Method!="GET"));
    }
    [TestMethod]
    public async Task CheckoutOfAnotherGroupDoesNotEnterShopOrClearOtherCart()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await SignIn(browser,shop:10);
        const string path="/checkout?shop=20";var fields=Fields(await Html(browser,path),"store-checkout");
        fields["Input.Action"]="review";fields["Input.Recipient"]="测试收件人";fields["Input.Phone"]="123456";fields["Input.Address"]="测试地址";
        using var review=await Post(browser,path,fields);
        var submit=Fields(WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync()),"store-checkout");submit["Input.Action"]="submit";
        using var response=await Post(browser,path,submit);Assert.AreEqual(HttpStatusCode.Redirect,response.StatusCode);
        Assert.HasCount(1,host.Backend.Commerce.Orders("alice",20));Assert.HasCount(0,host.Backend.Commerce.Orders("alice",10));
        Assert.HasCount(0,host.Backend.Commerce.Cart("alice",20).Items);Assert.HasCount(1,host.Backend.Commerce.Cart("alice",10).Items);
        Assert.AreEqual(10,(await browser.ContextAsync()).BrowseShop?.Id);
        using var detail=await browser.GetAsync(response.Headers.Location!.OriginalString);Assert.AreEqual(HttpStatusCode.OK,detail.StatusCode);
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(call=>call.Path.StartsWith("commerce/payment")));
    }
    [TestMethod]
    public async Task CartsKeepCurrenciesSeparateAndUnavailableShopVisible()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();
        using var login=await browser.GetAsync("/__test/signin/alice");
        host.Backend.Commerce.SetCart("alice",20,host.Backend.Commerce.Cart("alice",20) with{CurrencyCode="USD"});
        var html=await Html(browser,"/cart");Assert.Contains("CNY",html);Assert.Contains("USD",html);Assert.DoesNotContain("合并付款",html);
        Assert.Contains("/checkout?shop=10",html);Assert.Contains("/checkout?shop=20",html);Assert.DoesNotContain("/checkout?shop=30",html);
        host.Backend.Commerce.UnavailableCartShop=20;html=await Html(browser,"/cart");
        Assert.Contains("data-cart-shop=\"20\"",html);Assert.Contains("暂时无法读取本店购物车",html);Assert.DoesNotContain("/checkout?shop=20",html);
        Assert.Contains("/checkout?shop=10",html);
    }
    private static async Task SignIn(TestBrowser browser, string subject = "alice", int shop = 20)
    {
        using var login = await browser.GetAsync("/__test/signin/" + subject);
        using var selection = await browser.SelectAsync("browse", shop.ToString(), "/");
        Assert.AreEqual(HttpStatusCode.Redirect, selection.StatusCode);
    }
    private async Task<string> Html(TestBrowser browser, string path)
    {
        using var response = await browser.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.CancellationToken));
    }
    private static Dictionary<string, string> Fields(string html, string handler)
    {
        var form = Regex.Matches(html, "<form\\b[^>]*>.*?</form>", RegexOptions.Singleline)
            .Select(m => m.Value).Single(f => f.Contains("value=\"" + handler + "\"", StringComparison.Ordinal));
        var fields = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(form, "<input\\b[^>]*>", RegexOptions.Singleline))
        {
            string Attribute(string name) => Regex.Match(input.Value, name + "=\"([^\"]*)\"").Groups[1].Value;
            if (Attribute("type") == "hidden") fields[Attribute("name")] = Attribute("value");
        }
        return fields;
    }
    private static Task<HttpResponseMessage> Post(TestBrowser browser, string path, Dictionary<string, string> fields) =>
        browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://web.test" + path) { Content = new FormUrlEncodedContent(fields) });

    [TestMethod]
    public async Task MallShowsProductsAcrossShopsWithoutSelectingOrChangingTransactionContext()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        var empty = await Html(browser, "/"); Assert.Contains("店10规格商品", empty);Assert.Contains("店20规格商品",empty);
        Assert.DoesNotContain("先选择要消费的店铺",empty);Assert.DoesNotContain("shop-context-bar",empty);Assert.HasCount(0,host.Backend.Commerce.Calls);
        using var anonymous=await browser.GetAsync("/store/10/product/7");Assert.AreEqual(HttpStatusCode.OK,anonymous.StatusCode);
        Assert.Contains("登录后选购",WebUtility.HtmlDecode(await anonymous.Content.ReadAsStringAsync()));
        using var login = await browser.GetAsync("/__test/signin/alice");
        using var op = await browser.SelectAsync("operations", "10");
        using var selection = await browser.SelectAsync("browse", "20", "/");
        var html = await Html(browser, "/"); Assert.Contains("店20规格商品", html);Assert.Contains("店10规格商品",html);
        Assert.AreEqual(20,(await browser.ContextAsync()).BrowseShop?.Id);
        host.Backend.Commerce.Calls.Clear();
        using var mismatch = await browser.GetAsync("/store/10/product/7"); Assert.AreEqual(HttpStatusCode.OK, mismatch.StatusCode);
        Assert.Contains("加入购物车",WebUtility.HtmlDecode(await mismatch.Content.ReadAsStringAsync()));
        Assert.AreEqual(20,(await browser.ContextAsync()).BrowseShop?.Id);
        Assert.IsTrue(host.Backend.Commerce.Calls.All(c=>c.Method=="GET"));
    }

    [TestMethod]
    public async Task ProductFromAnotherShopCanBeAddedWithoutEnteringAndReturnsToOrigin()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await SignIn(browser,shop:20);
        const string path="/store/10/product/7?returnUrl=%2Fmap";
        var html=await Html(browser,path);Assert.Contains("product-detail-enter",html);
        var fields=Fields(html,"store-product");fields["Input.Quantity"]="1";fields["Input.Options[0]"]=CommerceBackend.Red.ToString();
        using var response=await Post(browser,path,fields);
        Assert.AreEqual(HttpStatusCode.Redirect,response.StatusCode);
        Assert.AreEqual("/map",response.Headers.Location?.AbsolutePath);
        Assert.AreEqual(20,(await browser.ContextAsync()).BrowseShop?.Id);
        Assert.HasCount(1,host.Backend.Commerce.Changes);
        Assert.IsTrue(host.Backend.Commerce.Calls.Any(call=>call.Shop==10&&call.Method!="GET"));
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(call=>call.Shop==20&&call.Method!="GET"));
    }

    [TestMethod]
    public async Task ProductIntentCannotBeReusedAgainstAnotherShopsProduct()
    {
        await using var host=await WorkspaceTestHost.StartAsync();using var browser=host.Browser();await SignIn(browser,shop:20);
        var fields=Fields(await Html(browser,"/store/20/product/7"),"store-product");fields["Input.Quantity"]="1";fields["Input.Options[0]"]=CommerceBackend.Red.ToString();
        using var response=await Post(browser,"/store/10/product/7",fields);
        Assert.AreNotEqual(HttpStatusCode.Redirect,response.StatusCode);
        Assert.HasCount(0,host.Backend.Commerce.Changes);
        Assert.AreEqual(20,(await browser.ContextAsync()).BrowseShop?.Id);
    }

    [TestMethod]
    public async Task ProductFormRequiresValidAttributesAndAddsToExistingVariantQuantity()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await SignIn(browser);
        var fields = Fields(await Html(browser, "/store/20/product/7"), "store-product");
        fields["Input.Quantity"] = "3";
        using var missing = await Post(browser, "/store/20/product/7", fields);
        Assert.Contains("必填规格", WebUtility.HtmlDecode(await missing.Content.ReadAsStringAsync(TestContext.CancellationToken))); Assert.HasCount(0, host.Backend.Commerce.Changes);
        fields["Input.Options[0]"] = CommerceBackend.Red.ToString();
        using var added = await Post(browser, "/store/20/product/7", fields);
        Assert.AreEqual(HttpStatusCode.Redirect, added.StatusCode);
        var change = host.Backend.Commerce.Changes.Single(); Assert.AreEqual(5, change.Quantity); Assert.AreEqual(4L, change.ExpectedRevision);
        CollectionAssert.AreEqual(new[] { CommerceBackend.Red }, change.AttributeValueIds);
    }

    [TestMethod]
    public async Task CartPostsPreserveVariantAndRejectConcurrentRevisionWithoutRetry()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await SignIn(browser);
        var fields = Fields(await Html(browser, "/store/20/cart"), "store-cart"); fields["Input.Action"] = "update:0"; fields["Input.Quantities[0]"] = "6";
        fields["Input.Quantities[0]"] = "not-a-number";
        using var invalid = await Post(browser, "/store/20/cart", fields);
        Assert.Contains("数量须为", WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync(TestContext.CancellationToken)));
        Assert.HasCount(0, host.Backend.Commerce.Changes);
        fields["Input.Quantities[0]"] = "6";
        host.Backend.Commerce.ConflictNext = true;
        using var conflict = await Post(browser, "/store/20/cart", fields);
        var html = WebUtility.HtmlDecode(await conflict.Content.ReadAsStringAsync(TestContext.CancellationToken)); Assert.Contains("购物车版本冲突", html); Assert.Contains("value=\"6\"", html);
        Assert.HasCount(1, host.Backend.Commerce.Changes);
        using var updated = await Post(browser, "/store/20/cart", fields); Assert.AreEqual(HttpStatusCode.Redirect, updated.StatusCode);
        Assert.AreEqual(6, host.Backend.Commerce.Cart("alice", 20).Items.Single().Quantity);
        CollectionAssert.AreEqual(new[] { CommerceBackend.Red }, host.Backend.Commerce.Changes.Last().AttributeValueIds);
    }

    [TestMethod]
    public async Task StaleShopOrAccountFormAndTamperedIntentCannotMutateCart()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await SignIn(browser);
        var fields = Fields(await Html(browser, "/store/20/cart"), "store-cart"); fields["Input.Action"] = "remove:0";
        using var selected = await browser.SelectAsync("browse", "10", "/cart");
        using var stale = await Post(browser, "/store/10/cart", fields); Assert.Contains("账号或店铺已切换", WebUtility.HtmlDecode(await stale.Content.ReadAsStringAsync(TestContext.CancellationToken)));
        using var bob = await browser.GetAsync("/__test/signin/bob"); using var bobShop = await browser.SelectAsync("browse", "20", "/cart");
        // Refresh CSRF for Bob while deliberately retaining Alice's protected intent.
        fields["__RequestVerificationToken"] = Fields(await Html(browser, "/store/20/cart"), "store-cart")["__RequestVerificationToken"];
        using var wrongAccount = await Post(browser, "/store/20/cart", fields); Assert.Contains("账号或店铺已切换", WebUtility.HtmlDecode(await wrongAccount.Content.ReadAsStringAsync(TestContext.CancellationToken)));
        fields["Input.Token"] += "tampered";
        using var tampered = await Post(browser, "/store/20/cart", fields); Assert.Contains("页面凭据无效", WebUtility.HtmlDecode(await tampered.Content.ReadAsStringAsync(TestContext.CancellationToken)));
        fields.Remove("__RequestVerificationToken"); using var csrf = await Post(browser, "/store/20/cart", fields); Assert.AreEqual(HttpStatusCode.BadRequest, csrf.StatusCode);
        Assert.HasCount(0, host.Backend.Commerce.Changes);
    }

    [TestMethod]
    public async Task CouponAndBundleUseSharedContractsAndCurrentCartRevision()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await SignIn(browser);
        var bundle = Fields(await Html(browser, "/store/20/bundle/9"), "store-bundle"); bundle["Input.Quantity"] = "2";
        using var added = await Post(browser, "/store/20/bundle/9", bundle); Assert.AreEqual(HttpStatusCode.Redirect, added.StatusCode);
        Assert.AreEqual(9L, host.Backend.Commerce.Changes.Single().BundleId);
        var coupon = Fields(await Html(browser, "/store/20/cart"), "store-cart"); coupon["Input.Action"] = "coupon"; coupon["Input.CouponCode"] = "OWN-COUPON";
        using var applied = await Post(browser, "/store/20/cart", coupon); Assert.AreEqual(HttpStatusCode.Redirect, applied.StatusCode);
        Assert.AreEqual("OWN-COUPON", host.Backend.Commerce.Cart("alice", 20).CouponCode);
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(c => c.Path.Contains("member", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task CheckoutRequiresReviewAndRetriesExactRequestAfterLostResponseAndClearedCart()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await SignIn(browser);
        var fields = Fields(await Html(browser, "/checkout"), "store-checkout");
        fields["Input.Action"] = "review"; fields["Input.Recipient"] = "测试收件人"; fields["Input.Phone"] = "123456"; fields["Input.Address"] = "测试地址";
        fields["Input.Points"] = "100"; fields["Input.GrantCode"] = "TASK";
        using var review = await Post(browser, "/checkout", fields);
        var reviewHtml = WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync(TestContext.CancellationToken)); Assert.Contains("21.00 CNY", reviewHtml); Assert.HasCount(0, host.Backend.Commerce.Checkouts);
        var submit = Fields(reviewHtml, "store-checkout"); submit["Input.Action"] = "submit";
        // Plain input tampering cannot change the protected, reviewed payload.
        submit["Input.Address"] = "篡改地址"; submit["Input.Points"] = "9999";
        host.Backend.Commerce.LoseNextCheckoutResponse = true;
        using var lost = await Post(browser, "/checkout", submit);
        var lostHtml = WebUtility.HtmlDecode(await lost.Content.ReadAsStringAsync(TestContext.CancellationToken)); Assert.Contains("提交结果尚未确认", lostHtml);
        Assert.HasCount(0, host.Backend.Commerce.Cart("alice", 20).Items);
        var retry = Fields(lostHtml, "store-checkout"); retry["Input.Action"] = "submit";
        using var recovered = await Post(browser, "/checkout", retry); Assert.AreEqual(HttpStatusCode.Redirect, recovered.StatusCode);
        Assert.HasCount(2, host.Backend.Commerce.Checkouts); Assert.AreEqual(host.Backend.Commerce.Checkouts[0], host.Backend.Commerce.Checkouts[1]);
        Assert.AreEqual("测试地址", host.Backend.Commerce.Checkouts[0].Shipping.Address); Assert.HasCount(1, host.Backend.Commerce.Orders("alice", 20));
        Assert.IsFalse(host.Backend.Commerce.Calls.Any(c => c.Path.StartsWith("commerce/payment", StringComparison.Ordinal)));
        using var detail = await browser.GetAsync(recovered.Headers.Location!.OriginalString); var detailHtml = WebUtility.HtmlDecode(await detail.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.Contains("待付款", detailHtml); Assert.Contains("前往本单收银台", detailHtml);
    }

    [TestMethod]
    public async Task OrdersAreSubjectAndShopScopedAndCancellationRequiresConfirmation()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await SignIn(browser);
        var id = Guid.NewGuid(); host.Backend.Commerce.Orders("alice", 20).Add(new StoreOrder(id, "ALICE-ONLY", 25, "CNY", 1, 0, DateTime.UtcNow, "{}"));
        var path = WebStoreDisplay.OrderUrl(20, id); var fields = Fields(await Html(browser, path), "store-order"); fields["Input.Action"] = "cancel";
        using var unconfirmed = await Post(browser, path, fields); Assert.Contains("请先确认", WebUtility.HtmlDecode(await unconfirmed.Content.ReadAsStringAsync(TestContext.CancellationToken)));
        Assert.AreEqual(1, host.Backend.Commerce.Orders("alice", 20).Single().OrderStatus);
        fields["Input.ConfirmCancel"] = "true"; using var cancelled = await Post(browser, path, fields);
        Assert.Contains("已取消", WebUtility.HtmlDecode(await cancelled.Content.ReadAsStringAsync(TestContext.CancellationToken)));
        await SignIn(browser, "bob"); var bob = await Html(browser, "/user/orders"); Assert.DoesNotContain("ALICE-ONLY", bob);
        using var forbidden = await browser.GetAsync(path); Assert.AreEqual(HttpStatusCode.NotFound, forbidden.StatusCode);
    }

    [TestMethod]
    public async Task PersonalDataUsesCurrentAccountAndDoesNotRequireShop()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var login = await browser.GetAsync("/__test/signin/bob");
        var fields = Fields(await Html(browser, "/profile/details"), "customer-profile"); fields["Input.Nickname"] = "修改后的昵称"; fields["Input.Email"] = "new@example.invalid";
        using var saved = await Post(browser, "/profile/details", fields); Assert.Contains("个人资料已保存", WebUtility.HtmlDecode(await saved.Content.ReadAsStringAsync(TestContext.CancellationToken)));
        Assert.AreEqual("bob", host.Backend.Commerce.Profiles.Single().Subject);
        Assert.Contains("修改后的昵称", await Html(browser, "/profile/details"));
        var addresses = await Html(browser, "/profile/addresses"); Assert.Contains("bob", addresses); Assert.DoesNotContain("alice", addresses);
        Assert.IsTrue(host.Backend.Commerce.Calls.All(c => c.Shop == 0 && c.Subject == "bob"));
    }

    [TestMethod]
    public async Task HistoryShopCanReadOrdersButCannotShopOrCheckout()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser(); await SignIn(browser);
        var legacy = await Html(browser, "/shops?kind=browse&returnUrl=%2Fuser%2Forders"); Assert.DoesNotContain("选择此店", legacy);
        using var selection = await browser.SelectAsync("browse", "30", "/user/orders"); Assert.AreEqual(HttpStatusCode.Redirect, selection.StatusCode);
        await Html(browser, "/user/orders"); host.Backend.Commerce.Calls.Clear();
        using var cart = await browser.GetAsync("/cart"); Assert.AreEqual(HttpStatusCode.OK, cart.StatusCode);
        Assert.IsTrue(host.Backend.Commerce.Calls.All(c=>c.Method=="GET"));
        using var stopped=await browser.GetAsync("/store/30/cart");Assert.AreEqual(HttpStatusCode.Conflict,stopped.StatusCode);
        using var checkout = await browser.GetAsync("/checkout"); Assert.AreEqual(HttpStatusCode.Conflict, checkout.StatusCode); Assert.HasCount(0, host.Backend.Commerce.Checkouts);
    }

    [TestMethod]
    public void PaymentLinksRequireCurrentBackendCapabilityAndSafeScheme()
    {
        var order = new StoreOrder(Guid.NewGuid(), "T", 1, "CNY", 1, 0, DateTime.UtcNow, "{}") { CanResumePayment = true };
        foreach (var url in new[] { "javascript:alert(1)", "data:text/html,test", "http://remote.invalid/pay", "https://user:pass@example.invalid/" })
            Assert.IsNull(WebStoreCommands.PaymentLink(order with { PayUrl = url }));
        Assert.AreEqual("https://cashier.example.invalid/pay", WebStoreCommands.PaymentLink(order with { PayUrl = "https://cashier.example.invalid/pay" }));
        Assert.IsNull(WebStoreCommands.PaymentLink(order with { PayUrl = "https://cashier.example.invalid/pay", CanResumePayment = false }));
    }

    [TestMethod]
    public async Task HeaderShowsLoginNameAndPrivateInboxIsAccountScopedWithoutShop()
    {
        await using var host = await WorkspaceTestHost.StartAsync(); using var browser = host.Browser();
        using var anonymous = await browser.GetAsync("/messages"); Assert.AreEqual(HttpStatusCode.Redirect, anonymous.StatusCode);
        using var login = await browser.GetAsync("/__test/signin/alice");
        var html = await Html(browser, "/messages");
        Assert.Contains("class=\"workspace-username\"", html); Assert.Contains(">alice</span>", html);
        Assert.Contains("href=\"/messages\"", html); Assert.Contains("私信", html); Assert.Contains("alice的私信", html);
        var thread = host.Backend.Commerce.Inbox("alice").Single().ThreadId;
        using var detail = await browser.GetAsync("/messages/" + thread);
        Assert.Contains("&lt;script&gt;", await detail.Content.ReadAsStringAsync(TestContext.CancellationToken));
        using var bob = await browser.GetAsync("/__test/signin/bob");
        var bobHtml = await Html(browser, "/messages"); Assert.Contains("bob的私信", bobHtml); Assert.DoesNotContain("alice的私信", bobHtml);
        using var forbidden = await browser.GetAsync("/messages/" + thread); Assert.AreEqual(HttpStatusCode.NotFound, forbidden.StatusCode);
        Assert.IsTrue(host.Backend.Commerce.Calls.All(c => c.Shop == 0 && c.Method == "GET"));
    }
}
