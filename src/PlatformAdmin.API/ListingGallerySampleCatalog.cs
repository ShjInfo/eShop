using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

internal static class ListingGallerySampleCatalog
{
    // Each ID identifies one published sample version. Give replacement images their own ID.
    private static readonly Dictionary<string, Sample[]> Samples = new(StringComparer.Ordinal)
    {
        ["G08"] = [new(new Guid("b9f4aff8-f4c7-42df-a048-18c751b7a0ed"), "番茄炒蛋", "demo-food-hot-dish.jpg")],
        ["G09"] = [new(new Guid("6eb5f3ce-bcc3-4b46-a6d2-5a0746a4cdea"), "卤鸡饭套餐", "demo-food-rice-set.jpg")],
        ["G10"] = [new(new Guid("c0b8bb02-60ca-494b-aa7f-4ca76919d4ee"), "红烧牛肉面", "demo-food-noodles.jpg")],
        ["G11"] = [new(new Guid("4fcb1440-1f65-4ebd-a6d1-74bf4e0a30d7"), "猪肉白菜水饺", "demo-food-snack.jpg")],
        ["S04"] = [new(new Guid("19371b58-62a4-4717-9e4f-2a3208e95804"), "空调上门检修", "demo-appliance-inspection.png")],
        ["S28"] = [new(new Guid("7cfa232f-8955-4d12-ac23-14f5b650ce08"), "空调上门检测", "demo-appliance-inspection.png")],
        ["S29"] = [new(new Guid("19c287be-7aca-423b-b359-41bbc86f1064"), "按件洗护", "demo-piece-laundry.jpg")],
        ["S30"] = [new(new Guid("ff70027a-3993-4227-9293-6b80bc19d2ff"), "平面设计与排版", "demo-menu-design.jpg")],
        ["S31"] = [new(new Guid("0c13e3a4-91c5-4981-82ec-70ceae998e42"), "定制团餐", "demo-group-catering.jpg")],
        ["S32"] = [new(new Guid("c6baf8f4-3473-4fdd-9681-1513aafd624a"), "宠物预约洗护", "demo-pet-grooming.jpg")],
        ["S05"] = [new(new Guid("c634f84c-56fa-4808-82d5-607cda9cc105"), "双人临时装卸", "demo-temporary-loading.png")],
        ["S07"] = [new(new Guid("008acaeb-f809-4ba8-aa52-17f5ca95f307"), "视频预约咨询", "demo-consultation-online.png")],
        ["S11"] = [new(new Guid("abc44ded-eaa4-4c16-ad26-2377e8bb5511"), "住宅租房中介", "demo-housing-referral.png")],
        ["S13"] = [new(new Guid("c13883a8-7e35-4d59-bc93-3754a29c3313"), "成人手机摄影小班", "demo-adult-photography-course.png")],
        ["S17"] = [new(new Guid("1992731e-94b6-48b8-99e7-46d254de9717"), "婚礼摄影跟拍", "demo-wedding-photography.png")],
        ["S25"] = [new(new Guid("08f0e769-000c-4afa-aca2-35e45509db25"), "活动音响租用", "demo-rental-audio-kit.jpg")],
        ["S19"] = [new(new Guid("7eedfc0b-60ff-4b24-a2d5-27649b760cf4"), "油烟机深洗", "demo-range-hood-cleaning.png")],
        ["S20"] = [new(new Guid("9a91c36a-7123-4dc3-920a-fa5b91ba296e"), "代递材料", "demo-delegation-delivery.png")],
        ["S21"] = [new(new Guid("be20df10-fe1d-4ad9-9394-0d4fca4d9656"), "上门喂猫", "demo-home-cat-care.png")],
        ["S22"] = [new(new Guid("7b63b360-2419-4b8d-8eca-1236d385d0ac"), "录音转写", "demo-recording-transcript.png")],
        ["S23"] = [new(new Guid("506471b5-ede5-4a12-a7b1-4e040eddd6bd"), "门店巡检", "demo-store-inspection.png")],
        ["S24"] = [new(new Guid("7befe49a-a3da-4add-812d-00fcdf7eeef4"), "四次园艺养护", "demo-garden-maintenance.png")],
        ["S26"] = [new(new Guid("02bfcd8e-1c4f-478e-b431-4bd2f8251d38"), "门店设备月度巡检", "demo-monthly-equipment-inspection.png")],
        ["S27"] = [new(new Guid("9fa9c962-c475-4904-a62f-d31e580af26f"), "四天小型犬寄养", "demo-pet-boarding.png")]
    };

    internal static ListingGallerySample[] Describe(string code) => Samples.TryGetValue(code, out var images)
        ? images.Select(image => new ListingGallerySample(image.Key, image.Name, "/images/" + image.File)).ToArray() : [];

    internal static async Task<ShopListingGalleryRepository.GalleryAsset?> ReadAsync(string code, Guid key, CancellationToken ct)
    {
        if (!Samples.TryGetValue(code, out var images) || images.SingleOrDefault(image => image.Key == key) is not { } sample)
            return null;
        await using var stream = typeof(ListingGallerySampleCatalog).Assembly.GetManifestResourceStream("ListingSamples." + sample.File)
            ?? throw new InvalidOperationException("Missing listing sample resource: " + sample.File);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return new(sample.File.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "image/png", buffer.ToArray());
    }

    private sealed record Sample(Guid Key, string Name, string File);
}
