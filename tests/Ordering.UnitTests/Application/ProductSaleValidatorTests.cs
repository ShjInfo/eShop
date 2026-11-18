using System.Net;
using System.Net.Http;

namespace eShop.Ordering.UnitTests.Application;

[TestClass]
public class ProductSaleValidatorTests
{
    [TestMethod]
    public async Task MissingDisabledOrIndividuallyUnavailableProductCannotBeSold()
    {
        using var client = new HttpClient(new Handler()) { BaseAddress = new Uri("http://catalog.test") };
        var validator = new ProductSaleValidator(client);
        Assert.IsTrue(await validator.CanSellAsync([1], CancellationToken.None));
        Assert.IsFalse(await validator.CanSellAsync([1, 2], CancellationToken.None));
        Assert.IsFalse(await validator.CanSellAsync([3], CancellationToken.None));
    }
    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""[{"id":1,"isAvailable":true},{"id":3,"isAvailable":false}]""", System.Text.Encoding.UTF8, "application/json") });
    }
}
