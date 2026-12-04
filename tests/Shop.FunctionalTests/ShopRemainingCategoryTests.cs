using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Dapper;
using eShop.StoreCommerce;
using Microsoft.AspNetCore.TestHost;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    public Task RemainingListingCategoriesStayAtDraftUntilTheirTradeWorkflowIsAvailable() => WithShopsAsync(async fixture =>
    {
        const string root = "/api/hosted-shops/1";
        const string listing = root + "/api/listing-templates";
        string[] codes = ["G08", "G09", "G10", "G11", "S19", "S20", "S21", "S22", "S23", "S24", "S26", "S27"];
        var now = DateTimeOffset.UtcNow;
        var buyer = Guid.NewGuid();
        await using var host = await OpenHostedAsync(fixture, timeProvider: new CleaningTestClock(now));
        host.Configuration["LocalCommerce:OrderDisputesEnabled"] = "true";
        host.Configuration["LocalCommerce:OccasionsEnabled"] = "true";
        host.Configuration["LocalCommerce:SampleServiceShopId"] = "1";
        using var api = host.GetTestClient();
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        await db.OpenAsync(Ct);
        var initial = await Counts();
        var templates = (await Read<ListingEditTemplate[]>(HttpMethod.Get, listing)).ToDictionary(template => template.Code);

        foreach (var code in codes)
        {
            var template = templates[code];
            Assert.IsTrue(template.DraftOnly, code);
            var draft = Guid.NewGuid();
            var templateGallery = $"{listing}/galleries/template/{code}";
            var gallery = await Read<ListingGallery>(HttpMethod.Get, templateGallery);
            var sample = gallery.Samples.FirstOrDefault();
            var food = code.StartsWith('G');
            if (food)
                Assert.IsNotNull(sample, code);
            if (sample is not null)
                await Read<ListingGallery>(HttpMethod.Post, $"{templateGallery}/samples/{sample.ImageKey:D}?revision={gallery.Revision}");

            var path = $"{listing}/drafts/{draft:D}";
            var fields = template.Fields.Where(field => field.Required).ToDictionary(field => field.Key, Sample);
            await Read<ListingEditDraft>(HttpMethod.Put, path, new SaveListingEditDraft(code, template.Version, template.Example, fields, 0));
            var saved = await Read<ListingEditDraft>(HttpMethod.Get, path);
            Assert.IsEmpty(saved.MissingFields, code);
            Assert.AreEqual(code, saved.TemplateCode);
            string? coverHash = null;
            if (sample is not null)
            {
                var draftGallery = $"{listing}/galleries/draft/{draft:D}";
                var attached = await Read<ListingGallery>(HttpMethod.Get, draftGallery);
                Assert.AreEqual(sample.ImageKey, attached.Images.Single(image => image.IsPrimary).ImageKey);
                using var image = await SendAsync(api, HttpMethod.Get, $"{draftGallery}/{sample.ImageKey:D}", Owner);
                Assert.AreEqual(HttpStatusCode.OK, image.StatusCode);
                coverHash = Convert.ToHexString(SHA256.HashData(await image.Content.ReadAsByteArrayAsync(Ct)));
            }

            var request = new { requestId = Guid.NewGuid(), expectedTotal = 60m, units = 2, expectedRevision = saved.Revision, location = "隔离门店" };
            host.Configuration[$"LocalCommerce:SampleServiceDrafts:{code}"] = draft.ToString("D");
            using var order = await SendAsync(api, HttpMethod.Post,
                $"{root}/commerce/sample-services/{code}/{draft:D}/checkout", buyer, request);
            Assert.AreEqual(HttpStatusCode.NotFound, order.StatusCode, code);

            HttpStatusCode? quoteStatus = null;
            if (!food)
            {
                var line = new { lineKey = Guid.NewGuid(), kind = "Reception", terms = "隔离试报价", worker = Owner, units = 1, unitPrice = 60m,
                    startsAt = now.AddHours(1), endsAt = now.AddHours(2) };
                using var quote = await SendAsync(api, HttpMethod.Post, $"{root}/api/occasion/quotes", Owner,
                    new { quoteKey = Guid.NewGuid(), category = code, buyer, title = template.Example, location = "隔离门店",
                        dueAt = now.AddHours(3), lines = new[] { line }, draftKey = draft });
                quoteStatus = quote.StatusCode;
                Assert.AreEqual(HttpStatusCode.BadRequest, quoteStatus, await quote.Content.ReadAsStringAsync(Ct));
            }

            Assert.AreEqual(initial, await Counts(), code);
            TestContext.WriteLine($"REMAINING_CATEGORY\t{code}\t{draft:D}\t{saved.Revision}\t{sample?.ImageKey}\t{coverHash}\t{(int)order.StatusCode}\t{(int?)quoteStatus}");
        }

        Task<(int Products, int Quotes, int Orders, int Payments)> Counts() => db.QuerySingleAsync<(int, int, int, int)>("""
            SELECT (SELECT count(*)::int FROM dbo.Product),
                (SELECT count(*)::int FROM dbo.OccasionQuote),
                (SELECT count(*)::int FROM dbo.ShopOrder),
                (SELECT count(*)::int FROM dbo.OnlineStockPayment)
            """);

        async Task<T> Read<T>(HttpMethod method, string path, object? data = null)
        {
            using var response = await SendAsync(api, method, path, Owner, data);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    }, reuseConnections: true);
}
