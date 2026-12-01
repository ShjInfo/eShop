using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Services.Catalog;

// Isolated visual data. No registrations, roles, carts or production products are changed.
internal static class PromotionDemoData
{
    internal const int ShopId = 990001;
    internal static ShopProduct[] Create(DateTimeOffset now)
    {
        var end = now.AddDays(2).AddHours(3);
        ShopVariantConfiguration Configuration(ShopProductOffer offer, string trial = "TryBeforeBuying") => new(
            [new(Guid.Parse("9e32bffa-8093-47e0-b013-557018c27b11"), "型号", "标准款", 0, Required: true),
             new(Guid.Parse("9e32bffa-8093-47e0-b013-557018c27b12"), "型号", "升级款", 50, Required: true)], [],
            [new(3, 85), new(10, 70)], offer, AllowsCoupons: true, AllowsRatings: true,
            TrialMode: trial, TrialTerms: trial == "TryBeforeBuying"
                ? "模拟规则：到店体验1天，体验后自行决定是否购买；未购买不收商品款。"
                : "模拟规则：收货体验3天，确认满意后按店铺约定付款；退还条件以活动规则为准。",
            HasPurchaseLottery: true, LotteryTerms: "模拟规则：完成购买后每单1次机会，奖品为20元店铺券，活动结束次日公布结果。本演示不抽奖、不发奖。");
        return [
            new() { Id = 1, Name = "运动手表 · 全优惠体验款", Price = 100, Published = true, AvailableStock = 100,
                Description = "模拟商品：券、组、尝、奖、满减、限折同时展示。型号加价由选型实时计算。",
                Variants = Configuration(new(true, 20, now.AddHours(-1), end)) },
            new() { Id = 2, Name = "骑行头盔 · 直降体验款", Price = 100, Published = true, AvailableStock = 100,
                Description = "模拟商品：每件直降15元，兼有满件阶梯及满意后付款规则。",
                Variants = Configuration(new(false, 15, now.AddHours(-1), end), "PayWhenSatisfied") },
            new() { Id = 3, Name = "户外背包 · 免单体验款", Price = 100, Published = true, AvailableStock = 100,
                Description = "模拟商品：活动期间优惠单价为0，后台仍保存基础价100元。",
                Variants = Configuration(new(true, 100, now.AddHours(-1), end)) },
            new() { Id = 4, Name = "保暖羽绒服 · 活动预告款", Price = 100, Published = true, AvailableStock = 100,
                Description = "模拟商品：明天开始8折，开始前仍为正常售价，倒计时指向开始时间。",
                Variants = Configuration(new(true, 20, now.AddDays(1), end.AddDays(1))) }
        ];
    }

    internal static CatalogItem Card(ShopProduct product) => new()
    {
        Id = product.Id, ShopId = ShopId, Name = product.Name, Description = product.Description,
        Price = product.Price, Variants = product.Variants, HasBundleOffer = true, AverageRating = 4.6m,
        PictureUri = $"fake_product_{product.Id:00}.png"
    };
}
