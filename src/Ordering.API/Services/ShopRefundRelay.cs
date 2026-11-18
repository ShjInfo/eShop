using System.Globalization;
using System.Text;
using System.Text.Json;
using eShop.Shop.API;
using Microsoft.EntityFrameworkCore;

namespace eShop.Ordering.API.Services;

internal sealed class ShopRefundRelay(IServiceScopeFactory scopes, IHttpClientFactory clients,
    IConfiguration configuration, ILogger<ShopRefundRelay> logger) : BackgroundService
{
    internal const string ClientName = "ShopRefundRelay";

    internal static async Task<IResult> AcceptAsync(HttpContext context, OrderingContext db, IConfiguration configuration,
        CancellationToken ct)
    {
        var secret = configuration["RefundCallbacks:ProviderSecret"];
        var (trusted, confirmation) = await ShopRefundSignature.ReadAsync(context.Request, secret, ct);
        if (!trusted)
            return Results.Problem(statusCode: 401, type: "untrusted_refund");
        if (confirmation is null || !confirmation.IsValid())
            return Results.Problem(statusCode: 400, type: "validation_error");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var key = confirmation.RefundKey;
        var payload = JsonSerializer.Serialize(confirmation, ShopRefundSignature.Json);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ordering.shop_refund_outbox(refund_key,shop_key,payload)
            VALUES({key},{confirmation.ShopKey},{payload}) ON CONFLICT(refund_key) DO NOTHING
            """, ct);
        if (inserted == 0)
        {
            var existing = await db.Database.SqlQuery<string>($"""
                SELECT payload AS "Value" FROM ordering.shop_refund_outbox WHERE refund_key={key}
                """).SingleAsync(ct);
            if (JsonSerializer.Deserialize<ShopRefundConfirmation>(existing, ShopRefundSignature.Json) != confirmation)
                return Results.Problem(statusCode: 409, type: "duplicate_request");
        }
        else
        {
            // Hosted checkout confirmations may originate entirely in the payment provider.
            // An existing platform request, when present, must agree with the confirmation.
            var legacy = await db.RefundRequests.Where(refund => refund.RefundKey == key).SingleOrDefaultAsync(ct);
            if (legacy is not null)
            {
                if (legacy.PlatformShopOrderKey != confirmation.PlatformShopOrderKey || legacy.Amount != confirmation.Amount)
                    return Results.Problem(statusCode: 409, type: "refund_payment_mismatch");
                legacy.Status = 2;
                legacy.ProcessedOnUtc = confirmation.OccurredOnUtc.UtcDateTime;
                await db.SaveChangesAsync(ct);
            }
        }
        await tx.CommitAsync(ct);
        return Results.Accepted(value: new { refundKey = key });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!configuration.GetSection("RefundCallbacks:Shops").GetChildren().Any())
                continue;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<OrderingContext>();
                var messages = await db.Database.SqlQueryRaw<PendingRefund>("""
                    WITH pending AS (
                        SELECT refund_key FROM ordering.shop_refund_outbox
                        WHERE delivered_on IS NULL AND next_attempt<=CURRENT_TIMESTAMP
                        ORDER BY next_attempt,refund_key LIMIT 5 FOR UPDATE SKIP LOCKED
                    )
                    UPDATE ordering.shop_refund_outbox AS item
                    SET attempts=item.attempts+1,
                        next_attempt=CURRENT_TIMESTAMP+make_interval(secs => LEAST(900, 60 + item.attempts*30))
                    FROM pending WHERE item.refund_key=pending.refund_key
                    RETURNING item.refund_key AS "RefundKey", item.shop_key AS "ShopKey", item.payload AS "Payload"
                    """).ToListAsync(stoppingToken);
                foreach (var message in messages)
                    await SendAsync(db, message, stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Refund relay will retry after {FailureType}.", error.GetType().Name);
            }
        }
    }

    private async Task SendAsync(OrderingContext db, PendingRefund message, CancellationToken ct)
    {
        var destination = configuration.GetSection($"RefundCallbacks:Shops:{message.ShopKey:D}");
        var secret = destination["Secret"];
        if (secret is not { Length: >= 32 } || !Uri.TryCreate(destination["Url"], UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && url.IsLoopback))
            || !url.AbsolutePath.EndsWith("/api/shop/refunds/callback", StringComparison.Ordinal)
            || !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
        {
            logger.LogWarning("Refund {RefundKey} has no configured delivery target.", message.RefundKey);
            return;
        }

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var body = Encoding.UTF8.GetBytes(message.Payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add(ShopRefundSignature.TimestampHeader, timestamp);
        request.Headers.Add(ShopRefundSignature.SignatureHeader,
            Convert.ToHexString(ShopRefundSignature.Sign(secret, timestamp, url.AbsolutePath, body)));
        using var client = clients.CreateClient(ClientName);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Refund {RefundKey} remains pending after shop returned {StatusCode}.",
                    message.RefundKey, (int)response.StatusCode);
                return;
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE ordering.shop_refund_outbox SET delivered_on=CURRENT_TIMESTAMP
                WHERE refund_key={message.RefundKey} AND delivered_on IS NULL
                """, ct);
        }
        catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Refund {RefundKey} delivery will be retried.", message.RefundKey);
        }
    }

    private sealed class PendingRefund
    {
        public Guid RefundKey { get; init; }
        public Guid ShopKey { get; init; }
        public string Payload { get; init; } = "";
    }
}
