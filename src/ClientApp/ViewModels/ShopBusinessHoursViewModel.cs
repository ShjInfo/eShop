using System.Collections.ObjectModel;
using System.Net;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class ShopBusinessHoursViewModel(IShopBusinessHoursService service, IShopWorkspaceService shops,
    CustomerContext customers, INavigationService navigation) : ViewModelBase(navigation)
{
    private static readonly string[] Days = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];
    private CustomerContext.Scope _account;
    private CancellationTokenSource _lifetime = new();
    private long _generation, _revision;
    private int? _requestedShop;
    private bool _active, _subscribed, _saving;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit)), NotifyPropertyChangedFor(nameof(CanSave))] private bool _isWorking;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEdit)), NotifyPropertyChangedFor(nameof(CanSave))] private bool _ready;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave))] private bool _needsReload;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _timeZoneId = "Asia/Shanghai";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private ShopDirectoryEntry _currentShop;
    public ObservableCollection<BusinessHoursDayEditor> Weekly { get; } = [];
    public ObservableCollection<BusinessHoursDayEditor> Exceptions { get; } = [];
    public ObservableCollection<string> TimeZones { get; } = new(["Asia/Shanghai", .. TimeZoneInfo.GetSystemTimeZones().Select(zone => zone.Id).Where(id => id != "Asia/Shanghai").Order(StringComparer.Ordinal)]);
    public bool CanEdit => Ready && !IsWorking;
    public bool CanSave => CanEdit && !NeedsReload;
    partial void OnEnabledChanged(bool value) { if (Ready) IsDirty = true; }
    partial void OnTimeZoneIdChanged(string value) { if (!string.IsNullOrWhiteSpace(value) && !TimeZones.Contains(value)) TimeZones.Add(value); if (Ready) IsDirty = true; }

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        var id = ShopContext.ReadShopId(query);
        if (id == _requestedShop) return;
        Invalidate(""); _requestedShop = id;
    }

    public override async Task InitializeAsync()
    {
        var account = customers.Current.Scope;
        _active = true;
        if (_lifetime.IsCancellationRequested) { _lifetime.Dispose(); _lifetime = new(); }
        if (!_subscribed) { customers.Changed += AccountChanged; _subscribed = true; }
        if (account == _account && Ready) return;
        await ReloadAsync();
    }

    public void Stop()
    {
        if (_saving) { NeedsReload = true; Message = "保存操作已中断，当前输入已保留。返回后请重新读取作息，核对保存结果。"; }
        _saving = false;
        _active = false; _generation++; _lifetime.Cancel(); IsWorking = false;
        if (_subscribed) { customers.Changed -= AccountChanged; _subscribed = false; }
    }
    private void AccountChanged()
    {
        if (_account is not null && !customers.IsCurrent(_account)) Invalidate("账号或连接已变更，请重新加载本店作息。");
    }
    private void Invalidate(string message)
    {
        _generation++; _lifetime.Cancel(); IsWorking = false; Ready = false; NeedsReload = false;
        _saving = false;
        ClearRows(); CurrentShop = null; IsDirty = false; Enabled = false; TimeZoneId = "Asia/Shanghai"; Message = message;
    }
    private void ClearRows()
    {
        foreach (var row in Weekly.Concat(Exceptions)) row.Changed -= MarkDirty;
        Weekly.Clear(); Exceptions.Clear();
    }
    private void MarkDirty() { if (Ready) IsDirty = true; }
    private bool Current(long generation, CustomerContext.Scope account, CancellationToken ct) =>
        _active && generation == _generation && !ct.IsCancellationRequested && customers.IsCurrent(account);
    private static ShopDirectoryEntry Owner(List<ShopDirectoryEntry> directory, int? requested)
    {
        var owned = directory.Where(shop => shop.CanManage).ToArray();
        if (owned.Length != 1 || requested.HasValue && owned[0].Id != requested.Value)
            throw new ShopOperationsRequestException(HttpStatusCode.Forbidden, "请先进入本人的经营店铺，再配置作息；不能改为其他店铺。");
        return owned[0];
    }

    public async Task ReloadAsync()
    {
        if (IsWorking) return;
        Invalidate(""); _active = true;
        _lifetime.Dispose(); _lifetime = new();
        var ct = _lifetime.Token; var generation = _generation; var account = _account = customers.Current.Scope;
        if (!account.IsAuthenticated) { Message = "请先登录店主账号。"; return; }
        IsWorking = true;
        try
        {
            var directory = await shops.GetStoreDirectoryAsync(true, ct);
            if (!Current(generation, account, ct)) return;
            var shop = Owner(directory, _requestedShop);
            var settings = await service.GetBusinessHoursAsync(shop.Id, ct);
            if (!Current(generation, account, ct)) return;
            Apply(settings); CurrentShop = shop;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) { if (Current(generation, account, ct)) Message = error.Message; }
        finally { if (generation == _generation) IsWorking = false; }
    }

    private void Apply(ShopBusinessHoursSettings settings)
    {
        Ready = false; ClearRows();
        Enabled = settings.Enabled; TimeZoneId = settings.TimeZoneId; _revision = settings.Revision;
        for (var day = 0; day < 7; day++)
        {
            var row = new BusinessHoursDayEditor { Name = Days[day], DayOfWeek = day };
            row.Load(settings.Weekly.FirstOrDefault(item => item.DayOfWeek == day)?.Periods ?? []);
            row.Changed += MarkDirty; Weekly.Add(row);
        }
        foreach (var exception in settings.Exceptions)
        {
            var row = new BusinessHoursDayEditor { Name = "日期例外", IsException = true, Date = exception.Date.ToDateTime(TimeOnly.MinValue) };
            row.Load(exception.Periods); row.Changed += MarkDirty; Exceptions.Add(row);
        }
        NeedsReload = false; Ready = true; IsDirty = false;
    }

    public void AddException()
    {
        if (!CanEdit) return;
        if (Exceptions.Count >= 366) { Message = "最多添加 366 个日期例外。"; return; }
        var row = new BusinessHoursDayEditor { Name = "日期例外", IsException = true };
        row.Changed += MarkDirty; Exceptions.Add(row); IsDirty = true;
    }
    public void RemoveException(BusinessHoursDayEditor row)
    {
        if (!CanEdit || !Exceptions.Remove(row)) return;
        row.Changed -= MarkDirty; IsDirty = true;
    }
    private ShopBusinessHoursSettings Request()
    {
        var exceptions = Exceptions.Select(row => new ShopBusinessException(row.Date is { } date ? DateOnly.FromDateTime(date)
            : throw new InvalidOperationException("请为日期例外选择日期。"), row.Request())).ToArray();
        if (exceptions.Select(row => row.Date).Distinct().Count() != exceptions.Length)
            throw new InvalidOperationException("同一日期不能重复配置，请修改已有日期例外。");
        return new(Enabled, TimeZoneId, Weekly.Select(row => new ShopBusinessDay(row.DayOfWeek, row.Request())).ToArray(), exceptions, _revision);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanSave || CurrentShop is null || _account is null) return;
        var generation = _generation; var account = _account; var ct = _lifetime.Token; var id = CurrentShop.Id;
        if (!Current(generation, account, ct)) { Invalidate("账号或连接已变更，请重新加载。"); return; }
        IsWorking = true; _saving = true; Message = "";
        try
        {
            var request = Request();
            var directory = await shops.GetStoreDirectoryAsync(true, ct);
            if (!Current(generation, account, ct)) return;
            Owner(directory, id);
            var saved = await service.SaveBusinessHoursAsync(id, request, ct);
            if (!Current(generation, account, ct)) return;
            Apply(saved); Message = "店铺作息已保存，网页端与客户端共用此配置。";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ShopOperationsRequestException error) when (error.Status == HttpStatusCode.Conflict)
        {
            if (Current(generation, account, ct)) { NeedsReload = true; Message = "作息已在其他页面修改。当前输入已保留，请重新加载最新配置后再编辑。"; }
        }
        catch (ShopOperationsRequestException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        { if (Current(generation, account, ct)) { Ready = false; Message = error.Message; } }
        catch (Exception error)
        {
            if (Current(generation, account, ct))
            {
                if (error is HttpRequestException or OperationCanceledException || error is ShopOperationsRequestException failure && (int)failure.Status >= 500)
                { NeedsReload = true; Message = "保存结果尚未确认，当前输入已保留。请重新读取作息后核对，避免覆盖其他修改。"; }
                else Message = error.Message;
            }
        }
        finally { if (generation == _generation) { IsWorking = false; _saving = false; } }
    }
}
