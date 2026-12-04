using System.Diagnostics;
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

        async Task<T> ReadAsync<T>(string path)
        {
            using var response = await SendAsync(api, HttpMethod.Get, path, Owner);
            Assert.AreEqual(System.Net.HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    }, reuseConnections: true);
}
