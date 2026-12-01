namespace eShop.Identity.API.Services;

public sealed record LedgerRelayLimits
{
    public long MaxCacheBytes { get; init; } = 500L * 1024 * 1024;
    public long MaxAccountCacheBytes { get; init; } = 32L * 1024 * 1024;
    public int MaxConnections { get; init; } = 64;
    public int MaxConcurrentReceives { get; init; } = 8;
    public void Validate()
    {
        if (MaxCacheBytes is < 33 or > 500L * 1024 * 1024 || MaxAccountCacheBytes < 33 || MaxAccountCacheBytes > MaxCacheBytes ||
            MaxConnections is < 1 or > 64 || MaxConcurrentReceives is < 1 or > 8)
            throw new InvalidOperationException("账本中转容量设置无效：全局缓存不能超过 500 MiB、连接不能超过 64、并发接收不能超过 8。");
    }
}
