namespace eShop.Identity.API.Services;

// Opaque encrypted packets only. This cache has no database, filesystem or distributed persistence.
public sealed class LedgerRelayCache
{
    private readonly TimeProvider _time;
    public LedgerRelayLimits Limits { get; }
    public LedgerRelayCache(TimeProvider time, LedgerRelayLimits limits)
    { limits.Validate(); _time = time; Limits = limits; }
    public const int MaxPacketBytes = 8 * 1024 * 1024;
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private sealed record Frame(byte[] Bytes, DateTimeOffset Expires);
    private readonly object _gate = new();
    private readonly Dictionary<(string Account, string Room, string Device), Frame> _frames = new();
    private long _bytes;
    public long CachedBytes { get { lock (_gate) return _bytes; } }

    public bool Put(string account, string room, string device, byte[] encrypted)
    {
        if (encrypted.Length is < 33 or > MaxPacketBytes) return false;
        lock (_gate)
        {
            SweepCore();
            bool photo = encrypted.Length >= 65 && encrypted.AsSpan(0, 5).SequenceEqual("ESHA1"u8);
            var cacheDevice = photo ? "blob:" + Convert.ToHexString(encrypted.AsSpan(5, 32)) : device;
            var key = (account, room, cacheDevice);
            var oldSize = _frames.GetValueOrDefault(key)?.Bytes.Length ?? 0;
            if (encrypted.Length > Limits.MaxCacheBytes || encrypted.Length > Limits.MaxAccountCacheBytes ||
                !photo && !_frames.ContainsKey(key) && _frames.Keys.Count(x => x.Account == account && !x.Device.StartsWith("blob:", StringComparison.Ordinal)) >= 16)
                return false;
            while (_frames.Where(x => x.Key.Account == account).Sum(x => (long)x.Value.Bytes.Length) - oldSize + encrypted.Length > Limits.MaxAccountCacheBytes ||
                !_frames.ContainsKey(key) && _frames.Keys.Count(x => x.Account == account) >= 512)
                Remove(_frames.Where(x => x.Key.Account == account && x.Key != key).MinBy(x => x.Value.Expires).Key);
            // Admission never grows past the hard limit: discard expired packets first, then the oldest ciphertext.
            while (_bytes - oldSize + encrypted.Length > Limits.MaxCacheBytes || !_frames.ContainsKey(key) && _frames.Count >= 4096)
            {
                var oldest = _frames.Where(x => x.Key != key).MinBy(x => x.Value.Expires);
                Remove(oldest.Key);
            }
            _bytes += encrypted.Length - oldSize;
            _frames[key] = new(encrypted.ToArray(), _time.GetUtcNow() + Lifetime);
            return true;
        }
    }

    public byte[][] Read(string account, string room, string exceptDevice)
    {
        lock (_gate)
        {
            SweepCore();
            return _frames.Where(x => x.Key.Account == account && x.Key.Room == room && x.Key.Device != exceptDevice)
                .Select(x => x.Value.Bytes).ToArray();
        }
    }
    public void Sweep() { lock (_gate) SweepCore(); }
    private void SweepCore()
    {
        var now = _time.GetUtcNow();
        foreach (var key in _frames.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray()) Remove(key);
    }
    private void Remove((string Account, string Room, string Device) key)
    { if (_frames.Remove(key, out var frame)) _bytes -= frame.Bytes.Length; }
}
