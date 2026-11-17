using System.Net;
using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.TestHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using SkiaSharp;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task StorefrontPersistsImagesFiltersRecommendationsAndAuditsModeration() => WithShopsAsync(async fixture =>
    {
        await using var host = await OpenHostedAsync(fixture);
        using var client = host.GetTestClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var ids = (await db.QueryAsync<int>("""
            INSERT INTO dbo.Product(Name,Price,Published) VALUES('青茶',12,true),('红茶',16,true) RETURNING Id::int
            """)).ToArray();
        const string view = "/api/hosted-shops/1/storefront";
        const string edit = view + "/edit";
        const string moderation = "/api/platform/shop-management/1/storefront";

        var blank = await Read(HttpMethod.Get, view);
        Assert.AreEqual(Guid.Empty, blank.Revision);
        Assert.IsNull(blank.LogoKey);
        Assert.IsNull(blank.CoverKey);
        Assert.IsNull(blank.Announcement);
        Assert.IsEmpty(blank.Featured);

        using var source = new SKBitmap(100, 100);
        source.Erase(SKColors.Teal);
        using var png = source.Encode(SKEncodedImageFormat.Png, 100);
        using var webp = source.Encode(SKEncodedImageFormat.Webp, 90);
        var input = new StorefrontSave(Guid.Empty, "周三到货", "#155E63", [ids[1], ids[0]], null, null, png.ToArray(), webp.ToArray());

        await Status(HttpMethod.Get, edit, Viewer, HttpStatusCode.Forbidden);
        await Status(HttpMethod.Put, edit, Viewer, HttpStatusCode.Forbidden, input);
        await Status(HttpMethod.Put, edit, OtherOwner, HttpStatusCode.Forbidden, input);
        await Status(HttpMethod.Put, edit, Owner, HttpStatusCode.RequestEntityTooLarge, input with { LogoUpload = new byte[2*1024*1024+1] });
        await Status(HttpMethod.Put, edit, Owner, HttpStatusCode.BadRequest, input with { LogoUpload = "fake JPEG"u8.ToArray() });
        await Status(HttpMethod.Put, edit, Owner, HttpStatusCode.BadRequest, input with { Announcement = new string('字', 201) });
        await Status(HttpMethod.Put, edit, Owner, HttpStatusCode.BadRequest, input with { Announcement = "代开发票请联系" });
        await Status(HttpMethod.Put, edit, Owner, HttpStatusCode.BadRequest, input with { ThemeColor = "#FFFFFF" });
        await Status(HttpMethod.Put, edit, Owner, HttpStatusCode.BadRequest, input with { FeaturedProductIds = [1,2,3,4,5,6,7] });
        Assert.AreEqual(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ImageAsset WHERE Variant LIKE 'storefront-%'"));

        var saved = await Read(HttpMethod.Put, edit, Owner, input);
        Assert.AreNotEqual(Guid.Empty, saved.Revision);
        Assert.IsNotNull(saved.LogoKey);
        Assert.IsNotNull(saved.CoverKey);
        var published = await Read(HttpMethod.Get, view);
        Assert.AreEqual("周三到货", published.Announcement);
        Assert.AreEqual("#155E63", published.ThemeColor);
        CollectionAssert.AreEqual(new[] { ids[1], ids[0] }, published.Featured.Select(row => row.Id).ToArray());
        await Photo(saved.LogoKey!.Value, "image/png", 512, 512);
        await Photo(saved.CoverKey!.Value, "image/jpeg", 1200, 600);
        await Status(HttpMethod.Get, $"/api/hosted-shops/2/storefront/images/{saved.LogoKey:D}", null, HttpStatusCode.NotFound);
        await Status(HttpMethod.Put, edit, Owner, HttpStatusCode.Conflict, input);

        await db.ExecuteAsync("UPDATE dbo.Product SET Published=false WHERE Id=@Id", new { Id = ids[1] });
        CollectionAssert.AreEqual(new[] { ids[0] }, (await Read(HttpMethod.Get, view)).Featured.Select(row => row.Id).ToArray());
        await Status(HttpMethod.Get, moderation, Owner, HttpStatusCode.Forbidden);
        var hidden = await Read(HttpMethod.Put, moderation, Admin, new StorefrontModeration(saved.Revision, true, "复核装修内容"));
        Assert.IsTrue(hidden.Hidden);
        Assert.AreEqual("复核装修内容", (await Read(HttpMethod.Get, edit, Owner)).ModerationReason);
        var suppressed = await Read(HttpMethod.Get, view);
        Assert.IsTrue(suppressed.Hidden);
        Assert.IsNull(suppressed.LogoKey);
        Assert.IsNull(suppressed.Announcement);
        Assert.IsNull(suppressed.ModerationReason);
        Assert.IsEmpty(suppressed.Featured);
        await Status(HttpMethod.Get, $"{view}/images/{saved.LogoKey:D}", null, HttpStatusCode.NotFound);

        var replacement = await Read(HttpMethod.Put, edit, Owner,
            new StorefrontSave(hidden.Revision, null, null, [ids[0]], null, saved.CoverKey));
        Assert.IsTrue(replacement.Hidden);
        await Status(HttpMethod.Put, moderation, Admin, HttpStatusCode.Conflict, new StorefrontModeration(hidden.Revision, false, "旧审核版本"));
        var restored = await Read(HttpMethod.Put, moderation, Admin, new StorefrontModeration(replacement.Revision, false, "允许恢复"));
        Assert.IsFalse(restored.Hidden);
        var fresh = await Read(HttpMethod.Get, view);
        Assert.AreNotEqual(saved.Revision, fresh.Revision);
        Assert.IsNull(fresh.LogoKey);
        Assert.IsNull(fresh.Announcement);
        Assert.AreEqual(saved.CoverKey, fresh.CoverKey);
        await Status(HttpMethod.Get, $"{view}/images/{saved.LogoKey:D}", null, HttpStatusCode.NotFound);
        CollectionAssert.AreEquivalent(new[] { "RejectAnnouncement", "RejectAnnouncement", "Save", "Save", "Hide", "Restore" },
            (await db.QueryAsync<string>("SELECT Action FROM dbo.DocumentAudit WHERE EntityType='ShopStorefront'")).ToArray());

        var shopKey = await db.ExecuteScalarAsync<Guid>("SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1");
        var bucket = Path.Combine(fixture.Storage, "1", "shop-media");
        var shops = Path.Combine(bucket, "shops");
        var images = Path.Combine(shops, shopKey.ToString("N"));
        foreach (var file in Directory.EnumerateFiles(images, "storefront-*"))
            File.Delete(file);
        Directory.Delete(images);
        Directory.Delete(shops);
        Directory.Delete(bucket);

        async Task<StorefrontView> Read(HttpMethod method, string path, Guid? actor = null, object? body = null)
        {
            using var response = await SendAsync(client, method, path, actor, body);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            Assert.IsTrue(response.Headers.CacheControl?.NoStore ?? false);
            return (await response.Content.ReadFromJsonAsync<StorefrontView>(Ct))!;
        }

        async Task Status(HttpMethod method, string path, Guid? actor, HttpStatusCode expected, object? body = null)
        {
            using var response = await SendAsync(client, method, path, actor, body);
            Assert.AreEqual(expected, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        async Task Photo(Guid key, string mime, int width, int height)
        {
            using var image = await client.GetAsync($"{view}/images/{key:D}", Ct);
            Assert.AreEqual(HttpStatusCode.OK, image.StatusCode);
            Assert.AreEqual(mime, image.Content.Headers.ContentType?.MediaType);
            using var pixels = SKBitmap.Decode(await image.Content.ReadAsByteArrayAsync(Ct));
            Assert.AreEqual(width, pixels.Width);
            Assert.AreEqual(height, pixels.Height);
        }
    });
}
