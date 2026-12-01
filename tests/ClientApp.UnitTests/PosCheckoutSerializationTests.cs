using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace ClientApp.UnitTests;

[TestClass]
public sealed class PosCheckoutSerializationTests
{
    [TestMethod]
    public void ProductionContextSupportsBothCheckoutCompletionTenders()
    {
        var contextType = typeof(ShopRegistrationService).Assembly.GetType(
            "eShop.ClientApp.Services.Shops.ShopOperationsJsonContext", throwOnError: true)!;
        var context = (JsonSerializerContext)contextType.GetProperty("Default")!.GetValue(null)!;
        var type = context.GetTypeInfo(typeof(PosCheckoutCompletion)) as JsonTypeInfo<PosCheckoutCompletion>;
        Assert.IsNotNull(type, "The real client transport requires generated metadata before sending the request.");
        foreach (var input in new[] { new PosCheckoutCompletion(true), new PosCheckoutCompletion(false, 3, 4, "demo-reference") })
        {
            var json = JsonSerializer.Serialize(input, type);
            Assert.AreEqual(input, JsonSerializer.Deserialize(json, type));
            using var document = JsonDocument.Parse(json);
            Assert.AreEqual(input.Simulated, document.RootElement.GetProperty("simulated").GetBoolean());
        }
    }
}
