using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using eShop.Basket.API.Grpc;
using eShop.PlatformAdmin.API;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlatformAdmin.UnitTests;

[TestClass]
public sealed class ProductShareCartTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task CartRouteRejectsAnonymousAndCrossSiteThenUsesAuthenticatedCustomerForWholeBundle()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Identity:Url"] = "http://identity.test";
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, CustomerAuthentication>("test", _ => { });
        builder.Services.AddAuthorizationBuilder().AddPolicy("ShopApplicant", policy => policy.RequireAuthenticatedUser());
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("public-nearby", limiter =>
        { limiter.PermitLimit = 100; limiter.Window = TimeSpan.FromMinutes(1); }));
        builder.Services.AddDataProtection();
        builder.Services.AddHttpClient("PlatformMessageAccess").ConfigurePrimaryHttpMessageHandler(() => new ActiveCustomer());
        var cart = new Cart(); builder.Services.AddSingleton<IProductShareCart>(cart);
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter(); app.MapProductShareCart();
        await app.StartAsync(TestContext.CancellationToken);
        using var client = app.GetTestClient();
        const string url = "/share/shops/21/bundles/90/cart";
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(url, new { }, TestContext.CancellationToken)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-token");
        client.DefaultRequestHeaders.Add("X-Product-Cart", "1");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url, new { }, TestContext.CancellationToken)).StatusCode);
        Assert.AreEqual(0, cart.Calls);
        client.DefaultRequestHeaders.Remove("Sec-Fetch-Site"); client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        Assert.AreEqual(HttpStatusCode.OK, (await client.PostAsJsonAsync(url, new { buyerId = "another-customer" }, TestContext.CancellationToken)).StatusCode);
        Assert.AreEqual("customer-a", cart.Subject); Assert.AreEqual(new(21, 90, true), cart.Target); Assert.AreEqual(1, cart.Calls);
    }

    private sealed class Cart : IProductShareCart
    {
        internal int Calls; internal string? Subject; internal ProductShareTarget? Target;
        public Task<ProductShareCartResult> AddAsync(ProductShareTarget target, string subject, string bearer, Guid[] attributes, CancellationToken ct)
        { Calls++; Subject = subject; Target = target; return Task.FromResult(new ProductShareCartResult(1, 3, true, "整组加入") { BundleGroupCount = 1, PhysicalItemCount = 3 }); }
    }
    private sealed class ActiveCustomer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
    }
    private sealed class CustomerAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
            Request.Headers.Authorization == "Bearer test-token"
                ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "customer-a")], Scheme.Name)), Scheme.Name))
                : AuthenticateResult.NoResult());
    }

    [TestMethod]
    public void StoreSummarySeparatesSinglesGroupsAndMultipliesAllComponentQuantities()
    {
        var cart = new StoreCart(10, "CNY", [
            new(7, Guid.Empty, "单品", 199, 6, 100, true, false, true),
            new(0, Guid.Empty, "组合", 299, 2, 100, true, false, true)
            { BundleId = 90, Components = [new(7, "头盔", 1), new(8, "冰爪", 2)] },
            new(0, Guid.Empty, "另一组合", 10, 3, 100, true, false, true)
            { BundleId = 91, Components = [new(9, "配件", 4), new(10, "附赠品", 1)] }
        ]);
        var result = ProductShareCart.StoreResult(cart, 3, true);
        Assert.AreEqual(6L, result.SingleItemCount);
        Assert.AreEqual(5L, result.BundleGroupCount);
        Assert.AreEqual(27L, result.PhysicalItemCount); // 6 + 2*(1+2) + 3*(4+1)
        Assert.AreEqual(11, result.Count);
    }

    [TestMethod]
    public void StoreSummaryUsesWideArithmeticForLargeBundlesAndHandlesEmptyCart()
    {
        var empty = ProductShareCart.StoreResult(new(0, "CNY", []), 1, false);
        Assert.AreEqual(0L, empty.SingleItemCount + empty.BundleGroupCount + empty.PhysicalItemCount);
        var cart = new StoreCart(1, "CNY", [new(0, Guid.Empty, "大组合", 1, 999, 999, true, false, true)
            { BundleId = 1, Components = [new(1, "商品甲", int.MaxValue), new(2, "商品乙", 1)] }]);
        var result = ProductShareCart.StoreResult(cart, 1, true);
        Assert.AreEqual(2147483648L * 999, result.PhysicalItemCount);
        Assert.AreEqual(999L, result.BundleGroupCount);
    }

    [TestMethod]
    public void PlatformSummaryHasOnlySinglesAndSamePhysicalTotal()
    {
        var snapshot = new CustomerBasketResponse();
        snapshot.Items.Add(new BasketItem { ProductId = 7, Quantity = 2 });
        snapshot.Items.Add(new BasketItem { ProductId = 8, Quantity = 4 });
        var result = ProductShareCart.PlatformResult(snapshot);
        Assert.AreEqual(6L, result.SingleItemCount);
        Assert.AreEqual(0L, result.BundleGroupCount);
        Assert.AreEqual(6L, result.PhysicalItemCount);
    }

    [TestMethod]
    public void BundleAddsOneWholeGroupAndPreservesRevision()
    {
        var cart = new StoreCart(19, "CNY", [new(0, Guid.Empty, "组合", 25, 2, 20, true, false, true) { BundleId = 90 }]);
        var bundle = new StoreBundleOption(90, "组合", 25, 8, [new(7, "头盔", 1), new(8, "冰爪", 2)]);
        var change = ProductShareCart.ShopChange(cart, new(21, 90, true), [], bundle);
        Assert.AreEqual(90L, change.BundleId);
        Assert.AreEqual(0, change.ProductId);
        Assert.AreEqual(3, change.Quantity);
        Assert.AreEqual(19L, change.ExpectedRevision);
        Assert.AreEqual(2, cart.Items[0].Quantity);
    }

    [TestMethod]
    public void UnavailableBundleCannotBecomeIndividualProductChanges()
    {
        var cart = new StoreCart(1, "CNY", []);
        Assert.Throws<ShopRegistrationException>(() => ProductShareCart.ShopChange(cart, new(21, 90, true), [], null));
        Assert.Throws<ShopRegistrationException>(() => ProductShareCart.ShopChange(cart, new(21, 90, true), [], new(90, "组合", 25, 0, [new(7, "头盔", 1)])));
    }

    [TestMethod]
    public void IndividualProductOnlyIncrementsMatchingSpecification()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var cart = new StoreCart(4, "CNY", [new(7, Guid.Empty, "商品", 10, 3, 20, true, false, true) { AttributeValueIds = [a] }]);
        Assert.AreEqual(4, ProductShareCart.ShopChange(cart, new(21, 7), [a], null).Quantity);
        Assert.AreEqual(1, ProductShareCart.ShopChange(cart, new(21, 7), [b], null).Quantity);
    }

    [TestMethod]
    public void PlatformAdditionPreservesOtherProductsAndDoesNotMutateSnapshot()
    {
        var snapshot = new CustomerBasketResponse();
        snapshot.Items.Add(new BasketItem { ProductId = 7, Quantity = 2 });
        snapshot.Items.Add(new BasketItem { ProductId = 8, Quantity = 4 });
        var change = ProductShareCart.PlatformChange(snapshot, 7);
        Assert.AreEqual(3, change.Items[0].Quantity);
        Assert.AreEqual(4, change.Items[1].Quantity);
        Assert.AreEqual(2, snapshot.Items[0].Quantity);
        Assert.AreEqual(1, ProductShareCart.PlatformChange(snapshot, 9).Items.Single(row => row.ProductId == 9).Quantity);
    }

    [TestMethod]
    public void BrowserCommandsRequireCustomHeaderJsonAndSameOrigin()
    {
        var request = new DefaultHttpContext().Request;
        request.ContentType = "application/json";
        Assert.IsFalse(ProductShareBrowserSession.IsSameOriginCommand(request));
        request.Headers["X-Product-Cart"] = "1";
        request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.IsFalse(ProductShareBrowserSession.IsSameOriginCommand(request));
        request.Headers["Sec-Fetch-Site"] = "same-origin";
        Assert.IsTrue(ProductShareBrowserSession.IsSameOriginCommand(request));
    }
}
