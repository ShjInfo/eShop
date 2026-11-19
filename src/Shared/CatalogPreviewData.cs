namespace eShop.ProductDisplay;

public sealed record PreviewComponent(int ProductId, string Name, int Quantity);
public sealed record PreviewProduct(int Id, string Name, string Description, string ImageName,
    ProductDisplayInput Display, PreviewComponent[] Components);

// This fixture is shared by the Debug card gallery and development-only browser preview.
// The date is part of the link, so separate processes use identical campaign boundaries.
public static class CatalogPreviewData
{
    public static PreviewProduct[] Create(DateOnly day)
    {
        var anchor = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var active = new DisplayOffer(true, 20, anchor.AddDays(-1), anchor.AddDays(3));
        return
        [
            new(100, "冒险家 GPS 运动手表 · 户外多功能长续航版", "坚固耐用的户外运动手表，支持 GPS 定位、高度计及指南针，清晰显示运动信息。此为模拟商品，供卡片及分享页效果验收。", "fake_product_01.png",
                new(100, active, [new(3, 65)], true, true, true, "TryBeforeBuying", true, 4.2m), []),
            new(101, "轻羽骑行头盔 · 通勤运动款", "轻量骑行头盔，兼顾通风与佩戴舒适度。此为模拟商品。", "fake_product_02.png",
                new(199, new(false, 30, anchor.AddDays(-1), anchor.AddDays(2)), AllowsCoupons: true, TrialMode: "PayWhenSatisfied", AverageRating: 5), []),
            new(102, "高山 45L 户外背包 · 限时体验款", "分区收纳、加固肩带，适合日常出行及户外徒步。此为模拟商品。", "fake_product_03.png",
                new(129, new(true, 100, anchor.AddDays(-1), anchor.AddDays(1)), HasBundle: true, AverageRating: 3.3m), []),
            new(103, "高山峰羽绒服 · 轻量保暖款", "轻盈保暖的户外羽绒服，适合低温出行。此为模拟商品。", "fake_product_04.png",
                new(249.99m, new(true, 15, anchor.AddDays(1), anchor.AddDays(4)), AllowsCoupons: true, HasLottery: true, AverageRating: 2.2m), []),
            new(104, "高山融合滑雪护目镜", "防风护目镜，提供清晰视野。此为模拟商品。", "fake_product_05.png",
                new(79.99m, Tiers: [new(3, 69), new(10, 59)], HasBundle: true, AverageRating: 1), []),
            new(105, "户外防滑冰爪 · 登山装备", "便携防滑冰爪，适合户外冰雪路面。此为模拟商品。", "fake_product_06.png", new(59.90m), []),
            new(106, "冒险家 GPS 运动手表 · 标准款", "标准款户外运动手表，已结束优惠活动。此为模拟商品。", "fake_product_01.png",
                new(199.99m, new(true, 20, anchor.AddDays(-3), anchor.AddDays(-1)), AverageRating: 0), []),
            new(107, "骑行组合 · 头盔 + 防滑冰爪", "整套组合包含骑行头盔和防滑冰爪各一件。此为模拟商品。", "fake_product_02.png",
                new(258.90m, HasBundle: true, AverageRating: 4.6m), [new(101, "轻羽骑行头盔 · 通勤运动款", 1), new(105, "户外防滑冰爪 · 登山装备", 1)])
        ];
    }
}
