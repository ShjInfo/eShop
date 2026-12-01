using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace eShop.Identity.API.Services;

public static class PosCustomerTrafficProtection
{
    public static IServiceCollection AddPosCustomerTrafficProtection(this IServiceCollection services)
    {
        long lastWarning=Environment.TickCount64-60000;
        services.AddRateLimiter(options =>
        {
            RateLimitPartition<string> Partition(HttpContext c, bool shared)
            {
                if (!c.Request.Path.StartsWithSegments("/api/identity/internal/pos-customer"))
                    return RateLimitPartition.GetNoLimiter("other");
                // Use the actual connection, not caller-supplied forwarding headers or the secret itself.
                return RateLimitPartition.GetSlidingWindowLimiter(shared ? "pos-service" : c.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new SlidingWindowRateLimiterOptions { PermitLimit = shared ? 600 : 120,
                        Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0 });
            }
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext,string>(c => Partition(c, false)),
                PartitionedRateLimiter.Create<HttpContext,string>(c => Partition(c, true)));
            options.OnRejected = async (rejected, ct) =>
            {
                var c = rejected.HttpContext;
                var seconds = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait)
                    ? Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)) : 10;
                c.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                c.Response.Headers.CacheControl = "no-store";
                var now=Environment.TickCount64;var previous=Interlocked.Read(ref lastWarning);
                if (c.Request.Path.StartsWithSegments("/api/identity/internal/pos-customer")&&now-previous>=60000&&
                    Interlocked.CompareExchange(ref lastWarning,now,previous)==previous)
                    c.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("PosCustomerTraffic")
                        .LogWarning("POS identity lookup throttled. RetrySeconds={Seconds}", seconds);
                await Results.Problem(statusCode: 429, detail: "请求频繁，请稍后重试。").ExecuteAsync(c);
            };
        });
        return services;
    }
}
