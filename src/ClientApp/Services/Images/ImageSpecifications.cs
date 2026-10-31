namespace eShop.ClientApp.Services.Images;

public static class ImageSpecifications
{
    private static readonly IReadOnlyList<ImageSpecification> Values =
    [
        new(ImageSize.Thumbnail, "缩略图", "thumbnail", 256, 256, 80),
        new(ImageSize.Catalog, "列表图片", "catalog", 640, 640, 85),
        new(ImageSize.Detail, "详情图片", "detail", 1600, 1600, 90),
        new(ImageSize.Original, "原图", "original", null, null, 100)
    ];

    public static IReadOnlyList<ImageSpecification> All => Values;

    public static ImageSpecification Get(ImageSize size) =>
        Values.First(specification => specification.Size == size);
}
