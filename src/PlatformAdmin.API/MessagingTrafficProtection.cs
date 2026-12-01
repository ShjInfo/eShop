using System.Collections.Concurrent;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace eShop.PlatformAdmin.API;

/// <summary>Envelope limits only: never inspect encrypted application content.</summary>
public static class MessagingTrafficProtection
{
    internal sealed record Budget(string Kind, int Account, int Conversation);

    internal static Budget? Classify(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method)) return null;
        var path = context.Request.Path.Value?.TrimEnd('/') ?? "";
        if (!path.StartsWith("/api/messages", StringComparison.OrdinalIgnoreCase)) return null;
        if (path.Contains("/olm/", StringComparison.OrdinalIgnoreCase))
        {
            var action = path[(path.LastIndexOf('/') + 1)..];
            return action switch
            {
                "send" or "mail-put" => new("ciphertext", 3600, 1800),
                "keys" or "claim" or "confirmed" => new("pairing", 120, 60),
                "mail-begin" or "mail-commit" => new("mailbox", 60, 30),
                "excerpt-start" => new("witness", 12, 6),
                _ => null // Receiving, acknowledgements and status reconciliation must remain available.
            };
        }
        if (path.EndsWith("/witness/start", StringComparison.OrdinalIgnoreCase)) return new("witness", 12, 6);
        if (path.EndsWith("/contacts/request", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/contacts/share", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/discovery/request", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/contacts/shop/", StringComparison.OrdinalIgnoreCase)) return new("contact-request", 12, 6);
        if (path == "/api/messages" || path.EndsWith("/replies", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase)) return new("letter", 60, 30);
        if (path.EndsWith("/addresses/recognize", StringComparison.OrdinalIgnoreCase)) return new("recognition", 12, 6);
        return null;
    }

    internal static PartitionedRateLimiter<HttpContext> CreateLimiter() => PartitionedRateLimiter.CreateChained(
        PartitionedRateLimiter.Create<HttpContext, string>(c => Partition(c, false)),
        PartitionedRateLimiter.Create<HttpContext, string>(c => Partition(c, true)));

    private static RateLimitPartition<string> Partition(HttpContext context, bool conversation)
    {
        var budget = Classify(context);
        var actor = context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (budget is null || context.User.Identity?.IsAuthenticated != true || string.IsNullOrEmpty(actor))
            return RateLimitPartition.GetNoLimiter("unrestricted");
        var id = context.Request.RouteValues.GetValueOrDefault("id")?.ToString();
        if (conversation && !Guid.TryParse(id, out _)) return RateLimitPartition.GetNoLimiter("no-conversation");
        return RateLimitPartition.GetSlidingWindowLimiter($"{actor.Length}:{actor}:{budget.Kind}:{(conversation ? id : "account")}",
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = conversation ? budget.Conversation : budget.Account,
                Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0,
                AutoReplenishment = true
            });
    }

    public static IServiceCollection AddMessagingTrafficProtection(this IServiceCollection services)
    {
        var warnings = new ConcurrentDictionary<string,long>();
        services.AddRateLimiter(options =>
        {
            options.GlobalLimiter = CreateLimiter();
            options.OnRejected = async (rejected, ct) =>
            {
                var seconds = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait)
                    ? Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)) : 10;
                var c = rejected.HttpContext;
                c.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                c.Response.Headers.CacheControl = "no-store";
                // No account identifiers, message bodies, phone numbers or key material in logs.
                var category=Classify(c)?.Kind ?? "other";
                var now=Environment.TickCount64;
                var previous=warnings.GetOrAdd(category,now-60000);
                // A flood must not turn into one database/telemetry log write per rejected packet.
                if(now-previous>=60000&&warnings.TryUpdate(category,now,previous))
                    c.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("MessagingTraffic")
                        .LogWarning("Messaging requests throttled (sampled per category/minute). Category={Category} RetrySeconds={Seconds}",category,seconds);
                await Results.Problem(statusCode: 429, detail: "操作频繁，请稍后重试；未送达内容仍保留在本机或草稿中。")
                    .ExecuteAsync(c);
            };
        });
        return services;
    }
}
