using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using eShop.ClientApp.Services.Shops;

namespace ClientApp.UnitTests;

[TestClass]
public sealed class ShopDirectoryEntryTests
{
    [TestMethod]
    public void ProductionJsonContextKeepsLegacyDefaultsAndRoundTripsExtendedContract()
    {
        // The production context is internal. Resolve its generated list contract without widening its visibility.
        var contextType = typeof(ShopDirectoryEntry).Assembly.GetType(
            "eShop.ClientApp.Services.EShopJsonSerializerContext", throwOnError: true)!;
        var context = (JsonSerializerContext)contextType.GetProperty("Default")!.GetValue(null)!;
        var type = (JsonTypeInfo<List<ShopDirectoryEntry>>)context.GetTypeInfo(typeof(List<ShopDirectoryEntry>))!;
        var legacy = JsonSerializer.Deserialize(
            """[{"id":12,"name":"店","categoryName":"分类","address":"位置","canManage":true}]""", type)!.Single();
        Assert.AreEqual(new ShopDirectoryEntry(12, "店", "分类", "位置", true), legacy);
        Assert.IsTrue(legacy.IsOpen);
        Assert.IsFalse(legacy.SupportsPickup);
        Assert.IsNull(legacy.Latitude);
        Assert.IsNull(legacy.Longitude);
        Assert.IsNull(legacy.Announcement);
        Assert.IsNull(legacy.Phone);
        Assert.IsNull(legacy.WeChatId);
        Assert.IsNull(legacy.WeChatQrUrl);
        Assert.IsFalse(legacy.IsStaff);
        Assert.IsNull(legacy.Role);
        Assert.IsNull(legacy.Introduction);
        Assert.IsNull(legacy.BusinessHoursMessage);

        var entry = legacy with
        {
            Latitude = 0, Longitude = 121.4737, Rating = 4.75m, IsOpen = false,
            DeliveryRadiusMeters = 3500, SupportsPickup = true, CoverImageUrl = "https://example.test/cover.png",
            Announcement = "欢迎光临", Phone = "12345678901", WeChatId = "demo-shop",
            WeChatQrUrl = "https://example.test/wechat.png", IsStaff = true, Role = "Cashier", Introduction = "申请时填写的店铺介绍",
            BusinessHoursMessage = "本店休息中，仍可下单，营业后处理。"
        };
        var json = JsonSerializer.Serialize(new List<ShopDirectoryEntry> { entry }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var document = JsonDocument.Parse(json);
        CollectionAssert.AreEquivalent(new[]
        {
            "id", "name", "categoryName", "address", "canManage", "latitude", "longitude",
            "rating", "isOpen", "deliveryRadiusMeters", "supportsPickup", "coverImageUrl",
            "announcement", "phone", "weChatId", "weChatQrUrl", "isStaff", "role", "introduction", "businessHoursMessage", "historyOnly"
        }, document.RootElement[0].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.AreEqual(entry, JsonSerializer.Deserialize(json, type)!.Single());
    }
}
