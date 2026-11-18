using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Threading;
using eShop.Ordering.API.Services;
using eShop.Ordering.Infrastructure;
using eShop.Shop.API;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace eShop.Ordering.FunctionalTests;

public sealed class ShopRefundRelayTests
{
    private const string ProviderSecret = "isolated-provider-signing-key-not-for-production";
    private const string ShopSecret = "isolated-shop-signing-key-not-for-production";
    private const string Inbound = "/api/orders/refunds/confirmations";
    private const string Outbound = "/api/shop/refunds/callback";

    [Fact]
    public async Task SignedConfirmationIsDurableAndRetriesUntilShopAcknowledges()
    {
        var ct = TestContext.Current.CancellationToken;
        var configured = Environment.GetEnvironmentVariable("ESHOP_TEST_SHOP_CONNECTION");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(configured), "Set ESHOP_TEST_SHOP_CONNECTION for isolated relay test.");
        var name = "eshop_refund_relay_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(configured) { Database = "postgres", Pooling = false, PersistSecurityInfo = true };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync(ct);
        await using (var create = new NpgsqlCommand($"""CREATE DATABASE "{name}" """, admin))
            await create.ExecuteNonQueryAsync(ct);
        try
        {
            settings.Database = name;
            var shop = Guid.NewGuid();
            var shopHandler = new ShopHandler();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Configuration["RefundCallbacks:ProviderSecret"] = ProviderSecret;
            builder.Configuration[$"RefundCallbacks:Shops:{shop:D}:Secret"] = ShopSecret;
            builder.Configuration[$"RefundCallbacks:Shops:{shop:D}:Url"] = "http://127.0.0.1" + Outbound;
            builder.Services.AddDbContext<OrderingContext>(options => options.UseNpgsql(settings.ConnectionString));
            builder.Services.AddHostedService<ShopRefundRelay>();
            builder.Services.AddHttpClient(ShopRefundRelay.ClientName).ConfigurePrimaryHttpMessageHandler(() => shopHandler);
            await using var app = builder.Build();
            app.MapPost(Inbound, ShopRefundRelay.AcceptAsync);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OrderingContext>();
            await db.Database.MigrateAsync(ct);
            await app.StartAsync(ct);
            using var client = app.GetTestClient();
            var now = DateTimeOffset.UtcNow;
            var input = new ShopRefundConfirmation(Guid.NewGuid(), shop, Guid.NewGuid(), null, 12, 40,
                "CNY", "Succeeded", now.AddMinutes(-1), now);
            using (var unsigned = await client.PostAsync(Inbound, new ByteArrayContent([]), ct))
                Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
            using (var first = await SendAsync(client, input, ct))
                Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            using (var duplicate = await SendAsync(client, input, ct))
                Assert.Equal(HttpStatusCode.Accepted, duplicate.StatusCode);
            using (var conflict = await SendAsync(client, input with { Amount = 13 }, ct))
                Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal(1, await db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM ordering.shop_refund_outbox""").SingleAsync(ct));

            Assert.Equal(input, await shopHandler.First.Task.WaitAsync(TimeSpan.FromSeconds(20), ct));
            Assert.False(await DeliveredAsync(db, ct));
            await db.Database.ExecuteSqlRawAsync("UPDATE ordering.shop_refund_outbox SET next_attempt=CURRENT_TIMESTAMP", ct);
            Assert.Equal(input, await shopHandler.Second.Task.WaitAsync(TimeSpan.FromSeconds(20), ct));
            for (var i = 0; i < 30 && !await DeliveredAsync(db, ct); i++)
                await Task.Delay(100, ct);
            Assert.True(await DeliveredAsync(db, ct));
            Assert.Equal(2, shopHandler.Attempts);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"""DROP DATABASE "{name}" WITH (FORCE)""", admin);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static Task<bool> DeliveredAsync(OrderingContext db, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""SELECT delivered_on IS NOT NULL AS "Value" FROM ordering.shop_refund_outbox""").SingleAsync(ct);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, ShopRefundConfirmation input, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(input, ShopRefundSignature.Json);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, Inbound) { Content = new ByteArrayContent(bytes) };
        request.Headers.Add(ShopRefundSignature.TimestampHeader, timestamp);
        request.Headers.Add(ShopRefundSignature.SignatureHeader,
            Convert.ToHexString(ShopRefundSignature.Sign(ProviderSecret, timestamp, Inbound, bytes)));
        return await client.SendAsync(request, ct);
    }

    private sealed class ShopHandler : HttpMessageHandler
    {
        private int _attempts;
        public int Attempts => _attempts;
        public TaskCompletionSource<ShopRefundConfirmation> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ShopRefundConfirmation> Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStreamAsync(ct);
            var context = new DefaultHttpContext();
            context.Request.Path = request.RequestUri!.AbsolutePath;
            context.Request.Body = body;
            foreach (var header in request.Headers)
                context.Request.Headers[header.Key] = header.Value.ToArray();
            var (trusted, confirmation) = await ShopRefundSignature.ReadAsync(context.Request, ShopSecret, ct);
            if (!trusted || confirmation is null)
                return new(HttpStatusCode.Unauthorized);
            if (Interlocked.Increment(ref _attempts) == 1)
            {
                First.SetResult(confirmation);
                return new(HttpStatusCode.ServiceUnavailable);
            }
            Second.SetResult(confirmation);
            return new(HttpStatusCode.OK);
        }
    }
}
