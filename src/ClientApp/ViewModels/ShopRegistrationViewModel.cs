using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class ShopRegistrationViewModel : ViewModelBase
{
    private readonly IShopRegistrationService _service;
    private CancellationTokenSource _lifetime = new();
    private CancellationTokenSource _watch;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _ownerGlobalPersonId = "";
    [ObservableProperty] private string _shopCategoryId = "";
    [ObservableProperty] private string _storageId = "";
    [ObservableProperty] private string _addressId = "";
    [ObservableProperty] private string _url = "";
    [ObservableProperty] private bool _sslEnabled;
    [ObservableProperty] private string _secureUrl = "";
    [ObservableProperty] private string _hosts = "";
    [ObservableProperty] private string _shortDescription = "";
    [ObservableProperty] private string _fullDescription = "";
    [ObservableProperty] private string _message = "填写资料并注册店铺，再初始化数据库。";
    [ObservableProperty] private string _errorMessage = "";
    [ObservableProperty] private PlatformShopSummary _currentShop;
    [ObservableProperty] private PlatformShopSummary _selectedShop;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _isWatching;
    public ObservableCollection<PlatformShopSummary> Shops { get; } = new();

    public bool CanEdit => !IsWorking && CurrentShop is null;
    public bool CanRegister => CanEdit;
    public bool CanOperate => !IsWorking;
    public bool CanLoad => !IsWorking && SelectedShop is not null;
    public bool CanQuery => !IsWorking && CurrentShop is not null;
    public bool CanProvision => CanQuery && CurrentShop.DatabaseProvisioningStatus is 0 or 3;
    public bool HasShop => CurrentShop is not null;
    public bool IsNewShop => CurrentShop is null;
    public string ProvisionButtonText => CurrentShop?.DatabaseProvisioningStatus == 3 ? "重试初始化数据库" : "初始化数据库";

    public ShopRegistrationViewModel(IShopRegistrationService service, INavigationService navigationService)
        : base(navigationService) => _service = service;

    partial void OnIsWorkingChanged(bool value) => NotifyActions();
    partial void OnSelectedShopChanged(PlatformShopSummary value) => NotifyActions();
    partial void OnCurrentShopChanged(PlatformShopSummary value)
    {
        OnPropertyChanged(nameof(HasShop));
        OnPropertyChanged(nameof(IsNewShop));
        OnPropertyChanged(nameof(ProvisionButtonText));
        NotifyActions();
    }

    protected virtual void NotifyActions()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanRegister));
        OnPropertyChanged(nameof(CanOperate));
        OnPropertyChanged(nameof(CanLoad));
        OnPropertyChanged(nameof(CanQuery));
        OnPropertyChanged(nameof(CanProvision));
        RegisterCommand.NotifyCanExecuteChanged();
        ReloadShopsCommand.NotifyCanExecuteChanged();
        LoadShopCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        ProvisionCommand.NotifyCanExecuteChanged();
        NewShopCommand.NotifyCanExecuteChanged();
    }

    private int? _requestedShopId;

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("shopId", out var value) && int.TryParse(value?.ToString(), out var id) && id > 0)
            _requestedShopId = id;
    }

    public override async Task InitializeAsync()
    {
        ResetLifetime();
        await ReloadShopsAsync();
        if (_requestedShopId.HasValue)
        {
            var id = _requestedShopId.Value;
            _requestedShopId = null;
            await RunAsync(async ct => CurrentShop = await _service.GetShopAsync(id, ct));
        }
        if (CurrentShop is not null) await RefreshAsync();
    }

    protected void ResetLifetime()
    {
        if (_lifetime.IsCancellationRequested)
        {
            _lifetime.Dispose();
            _lifetime = new CancellationTokenSource();
        }
    }

    public void Stop()
    {
        _watch?.Cancel();
        _lifetime.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private Task ReloadShopsAsync() => RunAsync(async ct =>
    {
        var shops = await _service.GetShopsAsync(ct);
        Shops.Clear();
        foreach (var shop in shops) Shops.Add(shop);
        SelectedShop = Shops.FirstOrDefault(x => x.Id == CurrentShop?.Id);
    });

    [RelayCommand(CanExecute = nameof(CanRegister))]
    private Task RegisterAsync() => RunAsync(async ct =>
    {
        CurrentShop = await _service.RegisterAsync(CreateRegistrationRequest(), ct);
        Shops.Insert(0, CurrentShop);
        SelectedShop = CurrentShop;
        Message = "店铺注册成功。请点击“初始化数据库”继续。";
    });

    protected RegisterShopRequest CreateRegistrationRequest(bool requireOwner=true,bool requireAddress=true,bool requireUrl=true)
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 400)
            throw new InvalidOperationException("请填写店铺名称（最多 400 字）。");
        var owner=Guid.Empty;
        if (requireOwner&&(!Guid.TryParse(OwnerGlobalPersonId.Trim(), out owner) || owner == Guid.Empty))
            throw new InvalidOperationException("请填写有效的店主全局人员 ID（GUID）。");
        if (!int.TryParse(ShopCategoryId, out var category) || category <= 0
            || !int.TryParse(StorageId, out var storage) || storage <= 0)
            throw new InvalidOperationException("请选择有效的店铺分类和仓储。");
        var address=0;
        if(requireAddress&&(!int.TryParse(AddressId,out address)||address<=0))
            throw new InvalidOperationException("请填写有效的地址 ID。");
        if (requireUrl&&(string.IsNullOrWhiteSpace(Url) || Url.Trim().Length > 400))
            throw new InvalidOperationException("请填写店铺访问地址或标识（最多 400 字）。");
        if (SecureUrl.Trim().Length > 400 || Hosts.Trim().Length > 1000)
            throw new InvalidOperationException("HTTPS 地址最多 400 字，主机名最多 1000 字。");
        if (SslEnabled && (!Uri.TryCreate(SecureUrl.Trim(), UriKind.Absolute, out var secureUri) || secureUri.Scheme != "https"))
            throw new InvalidOperationException("启用 SSL 时，请填写有效的 HTTPS 地址。");
        return new RegisterShopRequest(Name.Trim(), owner, category, storage,
            address, Url.Trim(), SslEnabled, SecureUrl.Trim(), Hosts.Trim(), ShortDescription.Trim(), FullDescription.Trim());
    }

    [RelayCommand(CanExecute = nameof(CanLoad))]
    private Task LoadShopAsync() => RunAsync(async ct =>
    {
        CurrentShop = await _service.GetShopAsync(SelectedShop.Id, ct);
        Message = CurrentShop.StatusText;
        if (CurrentShop.DatabaseProvisioningStatus == 1) await WatchAsync(ct);
    });

    [RelayCommand(CanExecute = nameof(CanProvision))]
    private Task ProvisionAsync() => RunAsync(async ct =>
    {
        // Re-read before retrying: a previous request may already have started or completed.
        CurrentShop = await _service.GetShopAsync(CurrentShop.Id, ct);
        if (CurrentShop.DatabaseProvisioningStatus is 0 or 3)
        {
            var result = await _service.ProvisionAsync(CurrentShop.Id, ct);
            Message = result.Message;
            await WatchAsync(ct);
        }
        else if (CurrentShop.DatabaseProvisioningStatus == 1)
            await WatchAsync(ct);
        else Message = CurrentShop.StatusText;
    });

    [RelayCommand(CanExecute = nameof(CanQuery))]
    private Task RefreshAsync() => RunAsync(async ct =>
    {
        CurrentShop = await _service.GetShopAsync(CurrentShop.Id, ct);
        Message = CurrentShop.StatusText;
        if (CurrentShop.DatabaseProvisioningStatus == 1) await WatchAsync(ct);
    });

    private async Task WatchAsync(CancellationToken ct)
    {
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(ct);
        watch.CancelAfter(TimeSpan.FromMinutes(2));
        _watch = watch;
        IsWatching = true;
        try
        {
            // The provisioning script may not have written status 1 when POST returns.
            for (var attempt = 0; attempt < 60; attempt++)
            {
                CurrentShop = await _service.GetShopAsync(CurrentShop.Id, watch.Token);
                Message = CurrentShop.StatusText;
                if (CurrentShop.DatabaseProvisioningStatus is not (0 or 1)) return;
                await Task.Delay(TimeSpan.FromSeconds(2), watch.Token);
            }
            Message = "初始化仍未完成，已暂停自动查询。可点击“查询状态”继续查看。";
        }
        catch (OperationCanceledException) when (watch.IsCancellationRequested)
        {
            Message = "已暂停自动查询。数据库任务继续在后台执行，可稍后查询状态。";
        }
        finally
        {
            _watch = null;
            IsWatching = false;
        }
    }

    [RelayCommand]
    private void StopWatching() => _watch?.Cancel();

    [RelayCommand(CanExecute = nameof(CanOperate))]
    private void NewShop()
    {
        CurrentShop = null;
        SelectedShop = null;
        Name = OwnerGlobalPersonId = ShopCategoryId = StorageId = AddressId = Url = SecureUrl = Hosts = ShortDescription = FullDescription = "";
        SslEnabled = false;
        ErrorMessage = "";
        Message = "填写资料并注册店铺，再初始化数据库。";
    }

    protected async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsWorking || _lifetime.IsCancellationRequested) return;
        IsWorking = true;
        ErrorMessage = "";
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            ErrorMessage = exception is HttpRequestException or TaskCanceledException
                ? "连接服务失败。请查询状态或刷新已注册店铺列表确认结果后再操作。"
                : exception.Message;
        }
        finally { IsWorking = false; }
    }
}
