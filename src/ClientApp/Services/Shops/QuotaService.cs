#nullable enable
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using eShop.ClientApp.Services.Identity;

namespace eShop.ClientApp.Services.Shops;

public sealed class QuotaService(IIdentityService identity)
{
    private sealed record Snapshot(long Limit, long Remaining, DateTimeOffset Reset);
    private readonly Dictionary<(string Token, string Metric, int? Shop), Snapshot> _snapshots = new();
    private readonly object _gate = new();

    public const string UpgradeMessage = "本月额度已用完，请联系平台升级额度。";

    public static bool RequiresUpgrade(HttpResponseMessage response) => (int)response.StatusCode is 429 or 402;

    internal static QuotaExceededException CreateUpgradeError(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("X-Quota-Reset", out var dates) &&
            DateTimeOffset.TryParse(dates.FirstOrDefault(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var reset) &&
            reset > DateTimeOffset.UtcNow)
            return new QuotaExceededException(reset);

        var offset = TimeSpan.FromHours(8);
        var local = DateTimeOffset.UtcNow.ToOffset(offset);
        return new QuotaExceededException(new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, offset).AddMonths(1));
    }

    internal void Observe(HttpResponseMessage response, string metric, string token, int? shop = null)
    {
        if (Read("X-Quota-Metric") != metric ||
            !long.TryParse(Read("X-Quota-Limit"), NumberStyles.None, CultureInfo.InvariantCulture, out var limit) ||
            !long.TryParse(Read("X-Quota-Remaining"), NumberStyles.None, CultureInfo.InvariantCulture, out var remaining) ||
            remaining > limit ||
            !DateTimeOffset.TryParse(Read("X-Quota-Reset"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var reset))
            return;

        var key = (Key(response.RequestMessage?.Headers.Authorization?.Parameter ?? token), metric, shop);
        lock (_gate)
        {
            if (_snapshots.Count >= 64 && !_snapshots.ContainsKey(key)) _snapshots.Clear();
            _snapshots[key] = new(limit, remaining, reset);
        }

        string? Read(string name) => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
    }

    public async Task<string> LabelAsync(string metric, int? shop = null)
    {
        var token = await identity.GetAuthTokenAsync();
        if (string.IsNullOrEmpty(token)) return "";
        lock (_gate)
        {
            return _snapshots.TryGetValue((Key(token), metric, shop), out var snapshot) && snapshot.Reset > DateTimeOffset.UtcNow
                ? $"本月剩余 {snapshot.Remaining} 次" : "";
        }
    }

    private static string Key(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public sealed class QuotaExceededException(DateTimeOffset reset) : InvalidOperationException(QuotaService.UpgradeMessage)
{
    public DateTimeOffset Reset { get; } = reset;
}
