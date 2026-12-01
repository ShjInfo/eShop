#nullable enable
using eShop.ClientApp.Models.User;
using eShop.ClientApp.Services.Settings;
using eShop.ClientApp.Services.Shops;
using eShop.Nearby;

namespace eShop.ClientApp.Services.Identity;

public sealed class CustomerContext
{
    public sealed record Backend(string Identity, string Catalog, string Basket, string Orders, bool UseMocks);
    public sealed record Scope(Backend Environment, string? UserId, bool IsAuthenticated, long Revision);
    public sealed record Header(Scope Scope, string Name, IReadOnlyList<string> Roles, int UnreadCount);

    private readonly ISettingsService? _settings;
    private readonly object _gate = new();

    public CustomerContext(ISettingsService settings) => _settings = settings;

    internal CustomerContext() { }
    private readonly Dictionary<int, int> _basketCounts = new();
    private bool _hasShopBasketCounts;
    private Header? _header;
    private ShopDirectoryEntry? _currentShop;
    private readonly List<ShopDirectoryEntry> _recentShops = new();
    private DeviceLocation? _location;
    private NearbySnapshot? _nearby;
    private int _nearbyRadius = NearbyRadius.Default;

    public sealed record NearbySnapshot(DeviceLocation Center, int RadiusMeters, int Total,
        IReadOnlyList<NearbyShop> Shops);

    public sealed record DeviceLocation(double Latitude, double Longitude);

    // Device coordinates are shared by guest and signed-in views for this app run.
    public DeviceLocation? Location
    {
        get { lock (_gate) return _location; }
        set { lock (_gate) _location = value; }
    }

    public int NearbyRadiusMeters
    {
        get { lock (_gate) return _nearbyRadius; }
        internal set { lock (_gate) { _nearbyRadius = value; _nearby = null; } }
    }

    public NearbySnapshot? Nearby
    {
        get
        {
            ReadEnvironment();
            lock (_gate) return _nearby;
        }
    }

    internal void SetNearby(Scope expected, NearbySnapshot nearby)
    {
        ReadEnvironment();
        lock (_gate)
        {
            var scope = _header!.Scope;
            if (scope != expected && (scope.IsAuthenticated || expected.IsAuthenticated ||
                scope.Environment != expected.Environment)) return;
            if (nearby.RadiusMeters == _nearbyRadius)
                _nearby = nearby;
        }
    }

    public ShopDirectoryEntry? CurrentShop
    {
        get { ReadEnvironment(); lock (_gate) return _currentShop; }
    }

    // Session-only, customer/environment-scoped visit history. Leaving a shop keeps its shortcut.
    public IReadOnlyList<ShopDirectoryEntry> RecentShops
    {
        get { ReadEnvironment(); lock (_gate) return _recentShops.ToArray(); }
    }

    internal bool TrySetShop(Scope expected, ShopDirectoryEntry? shop)
    {
        ReadEnvironment();
        lock (_gate)
        {
            if (_header!.Scope != expected) return false;
            _currentShop = shop;
            if (shop is not null)
            {
                _recentShops.RemoveAll(item => item.Id == shop.Id);
                _recentShops.Insert(0, shop);
                if (_recentShops.Count > 10) _recentShops.RemoveAt(10);
            }
        }
        Changed?.Invoke();
        return true;
    }

    public event Action? Changed;

    public Header Current => ReadEnvironment();

    public bool IsCurrent(Scope expected) => Current.Scope == expected;

    public void Clear()
    {
        ReadEnvironment();
        lock (_gate)
        {
            var scope = _header!.Scope;
            Reset(scope.Environment, null, false, scope.Revision + 1);
        }
        Changed?.Invoke();
    }

    internal bool TrySetIdentity(Scope expected, UserInfo user)
    {
        ReadEnvironment();
        lock (_gate)
        {
            var scope = _header!.Scope;
            if (scope != expected) return false;

            // A guest profile is the existing anonymous customer, not an
            // account switch. Preserve public nearby results during its first
            // header refresh so entering a visible shop can use that snapshot.
            var subject = user.IsGuestIdentity || string.IsNullOrWhiteSpace(user.UserId) ? null : user.UserId;
            var authenticated = subject is not null && !user.IsGuestIdentity;
            if (scope.UserId != subject || scope.IsAuthenticated != authenticated)
                Reset(scope.Environment, subject, authenticated, scope.Revision + 1);

            var name = authenticated
                ? new[] { user.Name, user.PreferredUsername, user.Email }.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? ""
                : "";
            var roles = authenticated ? user.Roles ?? [] : [];
            if (_header!.Name == name && _header.Roles.SequenceEqual(roles) && _header.Scope == scope)
                return true;
            _header = _header with { Name = name, Roles = Array.AsReadOnly(roles.ToArray()) };
        }
        Changed?.Invoke();
        return true;
    }

    public int GetBasketCount(int? shopId)
    {
        ReadEnvironment();
        lock (_gate) return shopId is null&&_hasShopBasketCounts?_basketCounts.Where(pair=>pair.Key>0).Sum(pair=>pair.Value):_basketCounts.GetValueOrDefault(shopId ?? 0);
    }

    public bool TrySetBasketCount(Scope expected, int? shopId, int count)
    {
        ReadEnvironment();
        lock (_gate)
        {
            if (_header!.Scope != expected) return false;
            _basketCounts[shopId ?? 0] = Math.Max(0, count);
            if(shopId>0)_hasShopBasketCounts=true;
        }
        Changed?.Invoke();
        return true;
    }

    public bool TryReplaceShopBasketCounts(Scope expected,IReadOnlyDictionary<int,int> counts,bool complete)
    {
        ReadEnvironment();
        lock(_gate)
        {
            if(_header!.Scope!=expected)return false;
            if(complete)foreach(var key in _basketCounts.Keys.Where(key=>key>0).ToArray())_basketCounts.Remove(key);
            foreach(var pair in counts.Where(pair=>pair.Key>0))_basketCounts[pair.Key]=Math.Max(0,pair.Value);
            _hasShopBasketCounts=true;
        }
        Changed?.Invoke();return true;
    }

    public bool TrySetUnreadCount(Scope expected, int count)
    {
        ReadEnvironment();
        lock (_gate)
        {
            if (_header!.Scope != expected || !expected.IsAuthenticated) return false;
            _header = _header with { UnreadCount = Math.Max(0, count) };
        }
        Changed?.Invoke();
        return true;
    }

    private Header ReadEnvironment()
    {
        Header current;
        bool changed;
        lock (_gate)
        {
            var environment = new Backend(Normalize(_settings?.IdentityEndpointBase),
                Normalize(_settings?.GatewayCatalogEndpointBase), Normalize(_settings?.GatewayBasketEndpointBase),
                Normalize(_settings?.GatewayOrdersEndpointBase), _settings?.UseMocks == true);
            changed = _header is not null && _header.Scope.Environment != environment;
            if (_header is null || changed)
                Reset(environment, null, false, (_header?.Scope.Revision ?? -1) + 1);
            current = _header!;
        }
        if (changed) Changed?.Invoke();
        return current;
    }

    private void Reset(Backend environment, string? userId, bool authenticated, long revision)
    {
        _basketCounts.Clear();
        _hasShopBasketCounts=false;
        _currentShop = null;
        _recentShops.Clear();
        _nearby = null;
        _header = new Header(new Scope(environment, userId, authenticated, revision), "", [], 0);
    }

    private static string Normalize(string? endpoint) => endpoint?.Trim().TrimEnd('/') ?? "";
}
