using System.Net;
using System.Net.Http.Json;
using System.Text;
using Dapper;
using eShop.Shop.API;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Shop.FunctionalTests;

public sealed partial class ShopOperationsRouteTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PosCustomersCanSeeOnlyTheirOrdersAndClaimOnce(bool hosted) => WithShopsAsync(async fixture =>
    {
        var member = Guid.NewGuid();
        var phone = Guid.NewGuid();
        var anonymous = Guid.NewGuid();
        var outsider = Guid.NewGuid();
        var key = Guid.NewGuid().ToString("N");
        var lookups = 0;
        var identityBuilder = WebApplication.CreateSlimBuilder();
        identityBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var identity = identityBuilder.Build();
        identity.MapPost("/api/identity/internal/pos-customer", (HttpContext c, PosFixturePhone body) =>
        {
            Interlocked.Increment(ref lookups);
            return c.Request.Headers["X-Pos-Customer-Key"] != key ? Results.Unauthorized() :
                body.Phone == "13800000001" ? Results.Ok(phone) : Results.NotFound();
        });
        await identity.StartAsync(Ct);
        var url = identity.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        await using var platform = hosted ? await OpenHostedAsync(fixture) : null;
        using var direct = hosted ? null : OpenDirect("ShopHost.Runtime", fixture.FirstShop);
        using var client = hosted ? platform!.GetTestClient() : direct!.CreateClient();
        var config = (hosted ? platform!.Services : direct!.Services).GetRequiredService<IConfiguration>();
        config["PosCustomerLookup:Key"] = key;
        config["PosCustomerLookup:IdentityUrl"] = url;
        var pos = (hosted ? "/api/hosted-shops/1" : "") + "/api/shop/pos";
        var customer = hosted ? "/api/pos-orders" : "/api/shop/pos-customer/orders";
        var root = hosted ? "/api/pos-orders/1" : "/api/shop/pos-customer";
        var orderRoot = hosted ? root : customer;
        await using var db = new NpgsqlConnection(fixture.FirstShop);
        var warehouse = await db.ExecuteScalarAsync<long>("SELECT Id FROM dbo.Warehouse WHERE IsDefault");
        var product = await db.ExecuteScalarAsync<long>("""
            INSERT INTO dbo.Product(Name,Price,TrackInventory,VariantConfiguration)
            VALUES('F3 fixture',10,true,'{"AllowsComments":true,"AllowsRatings":true}') RETURNING Id
            """);
        await db.ExecuteAsync("""
            INSERT INTO dbo.AccountingPeriod(Year,Month)
            VALUES(extract(year FROM now() AT TIME ZONE 'UTC')::int,extract(month FROM now() AT TIME ZONE 'UTC')::int)
            ON CONFLICT DO NOTHING;
            SELECT dbo.inventory_post(@product,@warehouse,12,3,'Initial',gen_random_uuid(),NULL,'f3-fixture',NULL,NULL);
            """, new { product, warehouse });
        var terminal = await Read<PosTerminal>(HttpMethod.Post, pos + "/terminals", Owner,
            new PosTerminalInput(Guid.NewGuid(), "F3", warehouse), "terminal");
        var shift = await Read<PosShift>(HttpMethod.Post, pos + "/shifts", Owner,
            new PosOpenShift(Guid.NewGuid(), terminal.Id, 0m), "shift");
        var enrolled = await Read<PosMemberIdentity>(HttpMethod.Post, root + "/member", member);
        Assert.AreEqual(enrolled, await Read<PosMemberIdentity>(HttpMethod.Post, root + "/member", member));
        PosSaleInput Sale() => new(Guid.NewGuid(), shift.Id, [new(product, 2m)], new("Manual","Cash",20m));
        var memberSale = Sale() with { MemberCode = enrolled.MemberCode, CustomerPhone = "13800000001" };
        var memberReceipt = await Sell(memberSale);
        Assert.AreEqual(memberReceipt.OrderId, (await Sell(memberSale)).OrderId);
        Assert.IsNull(memberReceipt.ClaimCode);
        Assert.AreEqual(0, lookups, "Bound member code takes precedence over the phone.");
        var verifiedReceipt = await Sell(Sale() with { CustomerPhone = "13800000001" });
        Assert.IsNull(verifiedReceipt.ClaimCode);
        Assert.AreEqual(1,await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.MemberPointAccount"),"Verified platform customer must not be automatically enrolled in shop marketing.");
        var unverifiedReceipt = await Sell(Sale() with { CustomerPhone = "13800000002" });
        Assert.IsNotNull(unverifiedReceipt.ClaimCode);
        Assert.AreEqual(2, lookups);
        var daySale = await Sell(Sale());
        Assert.IsNotNull(daySale.ClaimCode);
        Assert.HasCount(0, await Orders(anonymous));
        Assert.HasCount(0, await Orders(outsider));
        Assert.AreEqual(memberReceipt.SaleKey, (await Orders(member)).Single().SaleKey);
        Assert.AreEqual(verifiedReceipt.SaleKey, (await Orders(phone)).Single().SaleKey);
        await ExpectAsync(client, HttpMethod.Get, orderRoot + $"/{memberReceipt.SaleKey:D}", outsider, HttpStatusCode.NotFound);
        var detail = await Read<PosCustomerOrderDetail>(HttpMethod.Get, orderRoot + $"/{memberReceipt.SaleKey:D}", member);
        Assert.AreEqual("POS", detail.Order.Channel);
        Assert.AreEqual(Owner, detail.Cashier);
        Assert.AreEqual(shift.Id, detail.ShiftId);
        Assert.AreEqual("Cash", detail.Order.Method);
        Assert.AreEqual("F3 fixture", detail.Items.Single().ProductName);
        Assert.AreEqual(20m, detail.Order.Amount);
        Assert.AreEqual(1, detail.Order.ShopId);
        var claim = new PosOrderClaim(Guid.ParseExact(daySale.ClaimCode.Split(':')[2], "N"));
        using var pdf = await SendAsync(client, HttpMethod.Get, pos + $"/sales/{daySale.OrderId}/receipt.pdf", Owner);
        Assert.AreEqual(HttpStatusCode.OK, pdf.StatusCode);
        Assert.StartsWith("%PDF", Encoding.Latin1.GetString(await pdf.Content.ReadAsByteArrayAsync(Ct)));
        Assert.AreEqual(daySale.SaleKey, await Read<Guid>(HttpMethod.Post, root + "/claim", anonymous, claim));
        await ExpectAsync(client, HttpMethod.Post, root + "/claim", anonymous, HttpStatusCode.Conflict, claim);
        await ExpectAsync(client, HttpMethod.Post, root + "/claim", outsider, HttpStatusCode.Conflict, claim);
        Assert.AreEqual(daySale.SaleKey, (await Orders(anonymous)).Single().SaleKey);
        Assert.HasCount(0, await Orders(outsider));
        var expired = new PosOrderClaim(Guid.ParseExact(unverifiedReceipt.ClaimCode.Split(':')[2], "N"));
        await db.ExecuteAsync("UPDATE dbo.ShopOrder SET PosClaimExpiresUtc=now()-interval '1 second' WHERE Id=@OrderId",
            new { unverifiedReceipt.OrderId });
        await ExpectAsync(client, HttpMethod.Post, root + "/claim", phone, HttpStatusCode.Conflict, expired);
        for (var attempt = 1; attempt < 8; attempt++)
            await ExpectAsync(client, HttpMethod.Post, root + "/claim", outsider, HttpStatusCode.Conflict, new PosOrderClaim(Guid.NewGuid()));
        await ExpectAsync(client, HttpMethod.Post, root + "/claim", outsider, HttpStatusCode.TooManyRequests, claim);

        var review = orderRoot + $"/{memberReceipt.SaleKey:D}/products/{product}/review";
        await ExpectAsync(client, HttpMethod.Put, review, outsider, HttpStatusCode.NotFound, new PosCustomerReview("foreign", null));
        await ExpectAsync(client, HttpMethod.Put, review, member, HttpStatusCode.NoContent, new PosCustomerReview("F3 fixture", 5));
        Assert.AreEqual(5, await db.ExecuteScalarAsync<int>("SELECT Rating FROM dbo.HostedProductReview WHERE PersonId=@member", new { member }));
        var returnPath = pos + $"/sales/{memberReceipt.OrderId}/returns";
        var line = memberReceipt.Lines.Single();
        await Read<PosRefundResult>(HttpMethod.Post, returnPath, Owner,
            new PosRefundInput(shift.Id, [new(line.DeliveryItemId, 1)], "fixture"), "refund-part");
        Assert.AreEqual("PartiallyRefunded", (await Orders(member)).Single().PaymentStatus);
        await Read<PosRefundResult>(HttpMethod.Post, returnPath, Owner,
            new PosRefundInput(shift.Id, [new(line.DeliveryItemId, 1)], "fixture"), "refund-rest");
        Assert.AreEqual("Refunded", (await Orders(member)).Single().PaymentStatus);
        Assert.AreEqual(4, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM dbo.ShopOrder WHERE PosCustomerEnabled"));
        Assert.AreEqual(3, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM dbo.DocumentAudit WHERE EntityType='PosSale' AND Action IN ('BindCustomer','ClaimCustomer')"));

        Task<PosReceipt> Sell(PosSaleInput input) => Read<PosReceipt>(HttpMethod.Post, pos + "/sales", Owner, input, input.SaleKey.ToString("N"));
        async Task<PosCustomerOrderRow[]> Orders(Guid actor) => hosted
            ? (await Read<PosCustomerOrderPage>(HttpMethod.Get, customer, actor)).Orders
            : await Read<PosCustomerOrderRow[]>(HttpMethod.Get, customer, actor);
        async Task<T> Read<T>(HttpMethod method, string path, Guid actor, object? body = null, string? operation = null)
        {
            using var response = await SendAsync(client, method, path, actor, body, operation);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    });

    private sealed record PosFixturePhone(string Phone);
}
