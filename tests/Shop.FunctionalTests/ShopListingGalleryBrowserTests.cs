using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using eShop.StoreCommerce;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task ListingGalleryBrowserPreservesCoverAndCopiesTheSavedGallery() => WithShopsAsync(async fixture =>
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_WEB_DLL")))
            Assert.Inconclusive("Build Shop.RepairBrowserHost before running the isolated shop browser.");

        var actors=NewRepairBrowserActors();
        await using var host=await OpenHostedAsync(fixture,loopback:true,browserTokens:actors.Values.ToDictionary(actor=>actor.Token,actor=>actor.Person));
        using var api=new HttpClient { BaseAddress=new Uri(host.Urls.Single()) };
        var artifacts=await RunCommerceBrowserAsync(api,actors,"listing-gallery-live.cjs",[],listingWorkspace:true);
        using var evidence=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifacts,"listing-gallery-browser.json"),Ct));
        var draftKey=evidence.RootElement.GetProperty("draftKey").GetGuid();
        var original=evidence.RootElement.GetProperty("originalKey").GetGuid();
        var sample=evidence.RootElement.GetProperty("sampleKey").GetGuid();
        const string root="/api/hosted-shops/1/api/listing-templates";
        var draft=await ReadAsync<ListingEditDraft>($"{root}/drafts/{draftKey:D}");
        Assert.AreEqual("S13",draft.TemplateCode);
        Assert.AreEqual("成人手机摄影小班（隔离验收草稿）",draft.Title);
        var templateGallery=await ReadAsync<ListingGallery>(root+"/galleries/template/S13");
        var draftGallery=await ReadAsync<ListingGallery>($"{root}/galleries/draft/{draftKey:D}");
        CollectionAssert.AreEqual(new[]{original,sample},draftGallery.Images.Select(image=>image.ImageKey).ToArray());
        CollectionAssert.AreEqual(templateGallery.Images,draftGallery.Images);
        Assert.AreEqual(sample,draftGallery.Images.Single(image=>image.IsPrimary).ImageKey);

        async Task<T> ReadAsync<T>(string path)
        {
            using var response=await SendAsync(api,HttpMethod.Get,path,Owner);
            Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });
}
