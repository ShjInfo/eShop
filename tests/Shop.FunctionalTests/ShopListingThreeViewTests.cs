using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task ListingThreeViewsAgreeOnTheSavedPrimaryAcrossPlatforms() => WithShopsAsync(async fixture =>
    {
        var actors = NewRepairBrowserActors();
        await using var host = await OpenHostedAsync(fixture, loopback: true,
            browserTokens: actors.Values.ToDictionary(actor => actor.Token, actor => actor.Person));
        using var api = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        const string counts = "SELECT (SELECT count(*) FROM dbo.Product), (SELECT count(*) FROM dbo.ShopOrder)";
        var before = await db.QuerySingleAsync<(long Products, long Orders)>(counts);
        const string root = "/api/hosted-shops/1/api/listing-templates";
        ListingLibraryVersion? published = null;
        const string library = "/api/platform/listing-library";
        if (Environment.GetEnvironmentVariable("ESHOP_TEST_LISTING_LIBRARY") == "1")
        {
            var copied = await CallAsync<ListingLibraryVersion>(HttpMethod.Post, $"{library}/copy", Admin, new ListingLibraryCopy("G08",1,null));
            var address = $"{library}/G08/{copied.Template.Version}";
            var fields = copied.Template.Fields.Select(f => f.Key == "dish_portion" ? f with { Label = "每盘净份量" } : f).ToArray();
            var edited = await CallAsync<ListingLibraryVersion>(HttpMethod.Put, address, Admin, new ListingLibraryEdit(copied.Revision,"单点热菜新版","番茄炒蛋",fields));
            var oldSample = edited.Samples.Single();
            edited = await CallAsync<ListingLibraryVersion>(HttpMethod.Delete,
                $"{address}/images/{oldSample.ImageKey:D}?revision={edited.Revision}", Admin);
            using var picture = await SendAsync(api,HttpMethod.Get,$"{root}/galleries/template/G08/samples/{oldSample.ImageKey:D}",Owner);
            Assert.AreEqual(HttpStatusCode.OK,picture.StatusCode);
            var fixtureCover=Environment.GetEnvironmentVariable("ESHOP_TEST_LISTING_LIBRARY_COVER");
            var bytes=fixtureCover is null?await picture.Content.ReadAsByteArrayAsync(Ct):await File.ReadAllBytesAsync(fixtureCover,Ct);
            using var upload=new HttpRequestMessage(HttpMethod.Post,$"{address}/images?revision={edited.Revision}&name={Uri.EscapeDataString("番茄炒蛋新版例图")}")
                {Content=new ByteArrayContent(bytes)};
            upload.Headers.Add("X-Test-Person",Admin.ToString());
            upload.Headers.Authorization=new("Bearer","active");
            using var imageReply=await api.SendAsync(upload,Ct);
            Assert.AreEqual(HttpStatusCode.OK,imageReply.StatusCode,await imageReply.Content.ReadAsStringAsync(Ct));
            var updated=(await imageReply.Content.ReadFromJsonAsync<ListingLibraryVersion>(Ct))!;
            Assert.AreNotEqual(oldSample.ImageKey,updated.Samples.Single().ImageKey);
            var review=await CallAsync<ListingLibraryVersion>(HttpMethod.Post,address+"/state",Admin,new ListingLibraryChange(updated.Revision,"submit","隔离三端验收",null));
            published=await CallAsync<ListingLibraryVersion>(HttpMethod.Post,address+"/state",Admin,new ListingLibraryChange(review.Revision,"publish","仅隔离店铺", [1]));
        }
        var templates = await ReadAsync<ListingEditTemplate[]>(root);
        var selected = Environment.GetEnvironmentVariable("ESHOP_TEST_LISTING_CODES")?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var queue = selected is null
            ? templates.OrderBy(template => template.Code == "G08" ? 0 : template.Code == "S25" ? 1 : 2).ToArray()
            : selected.Select(code => templates.Single(template => template.Code == code)).ToArray();
        var artifacts = await RunCommerceBrowserAsync(api, actors, "listing-three-views-live.cjs", new()
        {
            ["LISTING_FIXTURE_TEMPLATES"] = JsonSerializer.Serialize(queue.Select(t => new { code = t.Code, example = t.Example }))
        }, listingWorkspace: true);
        using var evidence = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(artifacts, "web-receipts.json"), Ct));
        var receipts = evidence.RootElement.EnumerateArray().ToArray();
        CollectionAssert.AreEqual(queue.Select(t => t.Code).ToArray(), receipts.Select(row => row.GetProperty("code").GetString()).ToArray());
        foreach (var row in receipts)
        {
            var key = row.GetProperty("draftKey").GetGuid();
            var gallery = await ReadAsync<ListingGallery>($"{root}/galleries/draft/{key:D}");
            Assert.AreEqual(row.GetProperty("second").GetGuid(), gallery.Images.Single(image => image.IsPrimary).ImageKey);
        }

        if (Environment.GetEnvironmentVariable("ESHOP_TEST_LISTING_NATIVE") == "1")
        {
            var repo = Environment.GetEnvironmentVariable("ESHOP_TEST_REPAIR_REPO")!;
            var start = new ProcessStartInfo("node")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = repo,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add(Path.Combine(repo, "tests", "WebApp.UnitTests", "listing-three-views-native.cjs"));
            start.Environment["LISTING_FIXTURE_API"] = api.BaseAddress.AbsoluteUri;
            start.Environment["LISTING_FIXTURE_TOKEN"] = actors["merchant"].Token;
            using var runner = Process.Start(start)!;
            try
            {
                var output = runner.StandardOutput.ReadToEndAsync(Ct);
                var errors = runner.StandardError.ReadToEndAsync(Ct);
                await runner.WaitForExitAsync(Ct);
                TestContext.WriteLine(await output);
                Assert.AreEqual(0, runner.ExitCode, await errors);
            }
            finally { if (!runner.HasExited) runner.Kill(entireProcessTree: true); }

            var windows = await File.ReadAllLinesAsync(Path.Combine(artifacts, "windows", "receipts.tsv"), Ct);
            var android = await File.ReadAllLinesAsync(Path.Combine(artifacts, "android", "receipts.tsv"), Ct);
            Assert.AreEqual(receipts.Length, windows.Length);
            Assert.AreEqual(receipts.Length, android.Length);
            for (var i = 0; i < receipts.Length; i++)
            {
                var web = receipts[i];
                var win = windows[i].Split('\t');
                var mobile = android[i].Split('\t');
                var key = web.GetProperty("draftKey").GetGuid();
                var original = web.GetProperty("first").GetGuid();
                var replacement = web.GetProperty("second").GetGuid();
                Assert.AreEqual(key, Guid.Parse(win[1]));
                Assert.AreEqual(key, Guid.Parse(mobile[1]));
                Assert.AreEqual(replacement, Guid.Parse(win[2]), win[0]);
                Assert.AreEqual(original, Guid.Parse(win[3]), win[0]);
                Assert.AreEqual(original, Guid.Parse(mobile[2]), mobile[0]);
                Assert.AreEqual(replacement, Guid.Parse(mobile[3]), mobile[0]);
                var gallery = await ReadAsync<ListingGallery>($"{root}/galleries/draft/{key:D}");
                Assert.AreEqual(replacement, gallery.Images.Single(image => image.IsPrimary).ImageKey, mobile[0]);
            }
        }
        Assert.AreEqual(before, await db.QuerySingleAsync<(long Products, long Orders)>(counts));
        if (published is not null)
        {
            var v=published.Template.Version;
            await CallAsync<ListingLibraryVersion>(HttpMethod.Post,$"{library}/G08/{v}/state",Admin,
                new ListingLibraryChange(published.Revision,"retire","隔离验收完成后验证停用",null));
            var g08=receipts.Single(row=>row.GetProperty("code").GetString()=="G08");
            var draft=await ReadAsync<ListingEditDraft>($"{root}/drafts/{g08.GetProperty("draftKey").GetGuid():D}");
            Assert.AreEqual(v,draft.Template!.Version);
            Assert.AreEqual("每盘净份量",draft.Template.Fields.Single(f=>f.Key=="dish_portion").Label);
            Assert.AreEqual(1,(await ReadAsync<ListingEditTemplate[]>(root)).Single(t=>t.Code=="G08").Version);
            var rentalKey=receipts.Single(row=>row.GetProperty("code").GetString()=="S25").GetProperty("draftKey").GetGuid();
            var rental=await ReadAsync<ListingEditDraft>($"{root}/drafts/{rentalKey:D}");
            Assert.AreEqual("240.00",rental.Fields["rental_fee"]);
            Assert.AreEqual("500.00",rental.Fields["deposit"]);
            Assert.IsNotNull(rental.Template!.Agreement);
            var supplement=await ReadAsync<ListingServiceAgreement>($"{root}/service-agreements/draft/{rentalKey:D}");
            Assert.Contains("设备与道具租用",supplement.Title);
        }

        Task<T> ReadAsync<T>(string path) => CallAsync<T>(HttpMethod.Get,path,Owner);
        async Task<T> CallAsync<T>(HttpMethod method,string path,Guid actor,object? data=null)
        {
            using var response = await SendAsync(api, method, path, actor,data);
            Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    }, reuseConnections: true);
}
