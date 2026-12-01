using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;
using eShop.StoreCommerce;

namespace eShop.ClientApp.ViewModels;

public partial class ShopAttributeDefinitionsViewModel(ShopRegistrationService service, INavigationService navigation, IDialogService dialogs)
    : ViewModelBase(navigation)
{
    private int? _shopId;
    private long? _editingId;
    private CancellationTokenSource _lifetime = new();
    public string[] Kinds { get; } = ["枚举", "数字", "布尔"];
    [ObservableProperty] private ShopDirectoryEntry[] _shops = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowShopSelector))]
    private ShopDirectoryEntry _currentShop;
    [ObservableProperty] private StoreAttributeDefinition[] _items = [];
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _values = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowValues))]
    private int _kind;
    public bool ShowValues => Kind != 2;
    public bool ShowShopSelector => CurrentShop is null && Shops.Length > 1;

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
        => _shopId = query.TryGetValue("shopId", out var value) ? int.TryParse(value?.ToString(), out var id) && id>0 ? id : 0 : null;

    public override Task InitializeAsync() => RunAsync(async ct =>
    {
        Items = [];
        CurrentShop = null;
        IsEditing = false;
        Shops = (await service.GetStoreDirectoryAsync(true, ct)).Where(shop => shop.CanManage).ToArray();
        var selection = ShopWorkspaceSelection.Resolve(Shops,_shopId,previous:CurrencyDisplayState.Current.LastShopId);
        var shop = selection.Selected;
        OnPropertyChanged(nameof(ShowShopSelector));
        if (shop is not null) await LoadShopAsync(shop, ct);
        else Message = selection.Message;
    });

    public void Stop() => _lifetime.Cancel();

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsWorking) return;
        if (_lifetime.IsCancellationRequested)
        {
            _lifetime.Dispose();
            _lifetime = new();
        }
        var ct = _lifetime.Token;
        IsWorking = true;
        Message = "";
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Message = ex.Message; }
        finally { IsWorking = false; }
    }

    private async Task LoadShopAsync(ShopDirectoryEntry shop, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CurrentShop = shop;
        IsEditing = false;
        Items = [];
        var items = await service.GetAttributeDefinitionsAsync(shop.Id, ct);
        ct.ThrowIfCancellationRequested();
        Items = items;
    }

    public Task SelectShopAsync(ShopDirectoryEntry shop) => RunAsync(ct => LoadShopAsync(shop, ct));
    [RelayCommand] private Task RefreshAsync() => CurrentShop is { } shop ? SelectShopAsync(shop) : InitializeAsync();
    [RelayCommand] private void Add() => Edit(null);

    public void Edit(StoreAttributeDefinition item)
    {
        if (IsWorking || CurrentShop is null)
        {
            if (CurrentShop is null) Message = "请先选择店铺。";
            return;
        }
        _editingId = item?.Id;
        Name = item?.Name ?? "";
        Kind = item?.Kind ?? 0;
        Values = item?.Values ?? "";
        IsEditing = true;
        Message = "";
    }

    [RelayCommand] private void CancelEdit() => IsEditing = false;

    [RelayCommand] private Task SaveAsync() => RunAsync(async ct =>
    {
        if (!IsEditing || CurrentShop is null) return;
        var saved = await service.SaveAttributeDefinitionAsync(CurrentShop.Id, _editingId, new(Name, Kind, Values), ct);
        ct.ThrowIfCancellationRequested();
        Items = Items.Where(item => item.Id != saved.Id).Append(saved).OrderBy(item => item.Name).ToArray();
        IsEditing = false;
        Message = "商品属性已保存。";
    });

    public Task DeleteAsync(StoreAttributeDefinition item) => RunAsync(async ct =>
    {
        if (CurrentShop is null || !Items.Contains(item)) return;
        if (!await dialogs.ShowConfirmationAsync($"删除属性「{item.Name}」？", "删除商品属性", "删除", "取消")) return;
        ct.ThrowIfCancellationRequested();
        await service.DeleteAttributeDefinitionAsync(CurrentShop.Id, item.Id, ct);
        ct.ThrowIfCancellationRequested();
        Items = Items.Where(row => row.Id != item.Id).ToArray();
        if (_editingId == item.Id) IsEditing = false;
        Message = "商品属性已删除。";
    });
}
