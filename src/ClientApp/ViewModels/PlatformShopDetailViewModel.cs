using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class PlatformShopDetailViewModel(IShopManagementService service, INavigationService navigation) : ViewModelBase(navigation)
{
    private int _shopId;
    private CancellationTokenSource _lifetime = new();
    [ObservableProperty] private ManagedShop _shop;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private int _selectedStatusIndex = -1;
    [ObservableProperty] private string _disabledReason = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _errorMessage = "";
    public IReadOnlyList<string> StatusOptions { get; } = new[] { "启用", "停用" };
    public bool CanEditStatus => Shop is not null && !IsLoading && !IsSaving;
    public bool ShowDisabledReason => SelectedStatusIndex == 1;
    partial void OnSelectedStatusIndexChanged(int value) => OnPropertyChanged(nameof(ShowDisabledReason));
    partial void OnShopChanged(ManagedShop value) => OnPropertyChanged(nameof(CanEditStatus));
    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(CanEditStatus));
    partial void OnIsSavingChanged(bool value) => OnPropertyChanged(nameof(CanEditStatus));
    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _shopId = query.TryGetValue("shopId", out var value) && int.TryParse(value?.ToString(), out var id) && id > 0 ? id : 0;
        Shop = null;
    }
    public override async Task InitializeAsync()
    {
        if (_lifetime.IsCancellationRequested) { _lifetime.Dispose(); _lifetime = new(); }
        await RefreshAsync();
    }
    public void Stop() => _lifetime.Cancel();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsLoading || IsSaving) return;
        Shop = null;
        ErrorMessage = "";
        Message = "";
        if (_shopId <= 0) { ErrorMessage = "店铺编号无效，请返回店铺列表重新选择。"; return; }
        IsLoading = true;
        var ct = _lifetime.Token;
        try
        {
            var row = await service.GetManagedShopAsync(_shopId, ct);
            ct.ThrowIfCancellationRequested();
            Shop = row;
            SelectedStatusIndex = row.IsDisabled ? 1 : 0;
            DisabledReason = row.DisabledReason ?? "";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { ErrorMessage = ex is HttpRequestException or TaskCanceledException ? "店铺详情加载失败，请检查网络后点击刷新。" : ex.Message; }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task SubmitStatusAsync()
    {
        if (!CanEditStatus) return;
        ErrorMessage = Message = "";
        if (SelectedStatusIndex is not (0 or 1)) { ErrorMessage = "请选择启用或停用。"; return; }
        if (SelectedStatusIndex == 1 && string.IsNullOrWhiteSpace(DisabledReason)) { ErrorMessage = "请填写停用原因。"; return; }
        if (DisabledReason.Length > 2000) { ErrorMessage = "停用原因最多 2000 字。"; return; }
        IsSaving = true;
        var ct = _lifetime.Token;
        try
        {
            var result = await service.ChangeShopStatusAsync(Shop.Id, new(SelectedStatusIndex == 1, DisabledReason.Trim(), Shop.StatusRevision), ct);
            ct.ThrowIfCancellationRequested();
            Shop = result;
            SelectedStatusIndex = result.IsDisabled ? 1 : 0;
            DisabledReason = result.DisabledReason ?? "";
            Message = result.IsDisabled && result.HostingMode == "self"
                ? "停用状态已保存；自有主机还需同步执行停用。" : "店铺状态已提交并保存。";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { ErrorMessage = ex is HttpRequestException or TaskCanceledException ? "提交结果未确认，请刷新详情核实后再重试。" : ex.Message; }
        finally { IsSaving = false; }
    }
}
