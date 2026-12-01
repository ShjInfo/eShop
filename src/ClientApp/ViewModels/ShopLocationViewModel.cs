using System.Net;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class ShopLocationViewModel(IShopLocationService service, IShopWorkspaceService shops,
    CustomerContext customers, INavigationService navigation) : ViewModelBase(navigation)
{
    private CustomerContext.Scope _account;
    private CancellationTokenSource _lifetime = new();
    private long _generation;
    private int? _requestedShop;
    private bool _active, _subscribed, _saving;
    private ShopLocationSettings _loaded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit)), NotifyPropertyChangedFor(nameof(CanSave))] private bool _isWorking;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit)), NotifyPropertyChangedFor(nameof(CanSave))] private bool _ready;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave))] private bool _needsReload;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _location = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Coordinates))] private double? _latitude;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Coordinates))] private double? _longitude;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private ShopDirectoryEntry _currentShop;
    public bool CanEdit => Ready && !IsWorking;
    public bool CanSave => CanEdit && !NeedsReload;
    public string Coordinates => Latitude.HasValue && Longitude.HasValue ? FormattableString.Invariant($"{Latitude:F6}, {Longitude:F6}（WGS84）") : "尚未选点";
    public string MapUrl => service.LocationMapUrl(Latitude, Longitude);
    partial void OnLocationChanged(string value) { if (Ready) IsDirty = true; }
    public void SelectPoint(double latitude, double longitude)
    {
        if (!CanEdit || !double.IsFinite(latitude) || !double.IsFinite(longitude) || Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180) return;
        Latitude = latitude; Longitude = longitude; IsDirty = true;
    }
    // A map modal may outlive an account, backend, or shop selection.
    public long SelectionVersion => _generation;
    public bool CanAcceptSelection(long version) => version == _generation && _account is not null && customers.IsCurrent(_account);
    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        var id = ShopContext.ReadShopId(query);
        if (id == _requestedShop) return;
        Invalidate(""); _requestedShop = id;
    }
    public override async Task InitializeAsync()
    {
        _active = true;
        if (!_subscribed) { customers.Changed += AccountChanged; _subscribed = true; }
        if (customers.Current.Scope == _account && Ready) return;
        await ReloadAsync();
    }
    private void AccountChanged() { if (_account is not null && !customers.IsCurrent(_account)) Invalidate("账号或连接已变更，请重新加载本店位置。"); }
    private void Invalidate(string message)
    {
        _generation++; _lifetime.Cancel(); _saving = false; IsWorking = false; Ready = false; NeedsReload = false;
        _loaded = null; CurrentShop = null; Location = ""; Latitude = Longitude = null; IsDirty = false; Message = message;
    }
    public void Stop()
    {
        if (_saving) { NeedsReload = true; Message = "保存结果尚未确认，请重新加载核对。"; }
        _saving = false; _active = false; _generation++; _lifetime.Cancel(); IsWorking = false;
        if (_subscribed) { customers.Changed -= AccountChanged; _subscribed = false; }
    }
    private bool Current(long version, CustomerContext.Scope account, CancellationToken ct) =>
        _active && version == _generation && !ct.IsCancellationRequested && customers.IsCurrent(account);
    private static ShopDirectoryEntry Owner(List<ShopDirectoryEntry> directory, int? requested)
    {
        var owned = directory.Where(shop => shop.CanManage).ToArray();
        if (owned.Length != 1 || requested.HasValue && owned[0].Id != requested)
            throw new ShopOperationsRequestException(HttpStatusCode.Forbidden, "请先进入本人的经营店铺，再配置店铺位置。");
        return owned[0];
    }
    public async Task ReloadAsync()
    {
        if (IsWorking) return;
        Invalidate(""); _active = true; _lifetime.Dispose(); _lifetime = new();
        var ct = _lifetime.Token; var version = _generation; var account = _account = customers.Current.Scope;
        if (!account.IsAuthenticated) { Message = "请先登录店主账号。"; return; }
        IsWorking = true;
        try
        {
            var directory = await shops.GetStoreDirectoryAsync(true, ct);
            if (!Current(version, account, ct)) return;
            var shop = Owner(directory, _requestedShop);
            var settings = await service.GetShopLocationAsync(shop.Id, ct);
            if (!Current(version, account, ct)) return;
            Apply(settings); CurrentShop = shop;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) { if (Current(version, account, ct)) Message = error.Message; }
        finally { if (version == _generation) IsWorking = false; }
    }
    private void Apply(ShopLocationSettings settings)
    {
        Ready = false; _loaded = settings; Location = settings.Location; Latitude = settings.Latitude; Longitude = settings.Longitude;
        Ready = true; IsDirty = false; NeedsReload = false;
    }
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanSave || CurrentShop is null || _loaded is null) return;
        var version = _generation; var account = _account; var ct = _lifetime.Token; var id = CurrentShop.Id;
        if (!Current(version, account, ct)) { Invalidate("账号或连接已变更，请重新加载。"); return; }
        IsWorking = true; _saving = true; Message = "";
        try
        {
            var input = _loaded with { Location = Location, Latitude = Latitude, Longitude = Longitude };
            var directory = await shops.GetStoreDirectoryAsync(true, ct);
            if (!Current(version, account, ct)) return;
            Owner(directory, id);
            var saved = await service.SaveShopLocationAsync(id, input, ct);
            if (!Current(version, account, ct)) return;
            Apply(saved); Message = "店铺位置已保存，街图将使用此位置。";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ShopOperationsRequestException error) when (error.Status == HttpStatusCode.Conflict)
        { if (Current(version, account, ct)) { NeedsReload = true; Message = "位置已变更，当前输入已保留，请重新加载后编辑。"; } }
        catch (ShopOperationsRequestException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        { if (Current(version, account, ct)) { Ready = false; Message = error.Message; } }
        catch (Exception error)
        {
            if (Current(version, account, ct))
            {
                NeedsReload = error is HttpRequestException or OperationCanceledException || error is ShopOperationsRequestException failure && (int)failure.Status >= 500;
                Message = NeedsReload ? "保存结果尚未确认，请重新加载本店位置后核对。" : error.Message;
            }
        }
        finally { if (version == _generation) { IsWorking = false; _saving = false; } }
    }
}
