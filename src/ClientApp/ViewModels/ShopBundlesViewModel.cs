using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Messaging;
using eShop.Bundles;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class BundleLineDraft(ShopBundleLine line) : ObservableObject
{
    public int ProductId => line.ProductId;
    public string ProductName => line.ProductName;
    [ObservableProperty] private string _quantity = line.Quantity.ToString(CultureInfo.CurrentCulture);
}

public partial class ShopBundlesViewModel(
    ShopRegistrationService service, IDialogService dialogs, INavigationService navigation) : ViewModelBase(navigation)
{
    private CancellationTokenSource _lifetime = new();
    private int? _requestedShop;
    private long _editingId;
    private int _productPage;
    private string _appliedSearch = "";

    public ObservableCollection<ShopBundle> Bundles { get; } = [];
    public ObservableCollection<BundleLineDraft> Lines { get; } = [];
    public ObservableCollection<ShopProduct> ProductChoices { get; } = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanManage))] private ShopDirectoryEntry _currentShop;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanManage))] private bool _isWorking;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private bool _hasNextProducts;
    [ObservableProperty] private bool _hasPreviousProducts;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _totalPrice = "";
    [ObservableProperty] private string _productSearch = "";

    public bool CanManage => CurrentShop is not null && !IsWorking;

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
        => _requestedShop = query.TryGetValue("shopId", out var value) && int.TryParse(value?.ToString(), out var id) ? id : null;

    public override Task InitializeAsync() => RunAsync(async ct =>
    {
        CurrentShop = null;
        Bundles.Clear();
        IsEditing = false;
        var shops = (await service.GetStoreDirectoryAsync(true, ct)).Where(shop => shop.CanManage).ToArray();
        ct.ThrowIfCancellationRequested();
        var id = _requestedShop ?? CurrencyDisplayState.Current.LastShopId;
        CurrentShop = shops.FirstOrDefault(shop => shop.Id == id)
            ?? (!_requestedShop.HasValue && shops.Length == 1 ? shops[0] : null);
        if (CurrentShop is null)
        {
            Message = "请先进入要管理的店铺，再打开商品组合。";
            return;
        }
        await LoadAsync(ct);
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

    private async Task LoadAsync(CancellationToken ct)
    {
        var result = await service.GetBundlesAsync(CurrentShop.Id, ct);
        ct.ThrowIfCancellationRequested();
        Bundles.Clear();
        foreach (var bundle in result) Bundles.Add(bundle);
    }

    [RelayCommand]
    private Task RefreshAsync() => CanManage ? RunAsync(LoadAsync) : Task.CompletedTask;

    [RelayCommand]
    private Task EditAsync(ShopBundle bundle) => CanManage ? RunAsync(async ct =>
    {
        _editingId = bundle?.Id ?? 0;
        Name = bundle?.Name ?? "";
        TotalPrice = bundle?.TotalPrice.ToString(CultureInfo.CurrentCulture) ?? "";
        Lines.Clear();
        foreach (var line in bundle?.Lines ?? []) Lines.Add(new(line));
        ProductSearch = _appliedSearch = "";
        ProductChoices.Clear();
        HasNextProducts = HasPreviousProducts = false;
        IsEditing = true;
        await LoadProductChoicesAsync(0, ct);
    }) : Task.CompletedTask;

    private async Task LoadProductChoicesAsync(int page, CancellationToken ct)
    {
        var result = await service.GetStoreProductsAsync(CurrentShop.Id, true, page, _appliedSearch, ct);
        ct.ThrowIfCancellationRequested();
        _productPage = result.PageIndex;
        HasPreviousProducts = _productPage > 0;
        HasNextProducts = ((long)_productPage + 1) * result.PageSize < result.Count;
        ProductChoices.Clear();
        foreach (var product in result.Data) ProductChoices.Add(product);
    }

    [RelayCommand]
    private Task SearchProductsAsync() => CanManage && IsEditing ? RunAsync(ct =>
    {
        _appliedSearch = ProductSearch?.Trim() ?? "";
        return LoadProductChoicesAsync(0, ct);
    }) : Task.CompletedTask;

    [RelayCommand]
    private Task PreviousProductsAsync() => CanManage && HasPreviousProducts ? RunAsync(ct => LoadProductChoicesAsync(_productPage - 1, ct)) : Task.CompletedTask;

    [RelayCommand]
    private Task NextProductsAsync() => CanManage && HasNextProducts ? RunAsync(ct => LoadProductChoicesAsync(_productPage + 1, ct)) : Task.CompletedTask;

    public void AddProduct(ShopProduct product)
    {
        if (!CanManage || !IsEditing || !ProductChoices.Contains(product)) return;
        if (Lines.Any(line => line.ProductId == product.Id))
        {
            Message = "此商品已加入套餐，可直接修改件数。";
            return;
        }
        Lines.Add(new(new(product.Id, 1, product.Name)));
        Message = "";
    }

    public void RemoveProduct(BundleLineDraft line)
    {
        if (CanManage && IsEditing) Lines.Remove(line);
    }

    [RelayCommand]
    private void CancelEdit() => IsEditing = false;

    [RelayCommand]
    private Task SaveAsync() => CanManage && IsEditing ? RunAsync(async ct =>
    {
        if (!decimal.TryParse(TotalPrice, out var price) || price < 0)
            throw new ArgumentException("请输入有效的非负套餐总价。");
        var lines = new List<ShopBundleLine>();
        foreach (var line in Lines)
        {
            if (!int.TryParse(line.Quantity, out var quantity) || quantity <= 0)
                throw new ArgumentException($"「{line.ProductName}」的件数须为正整数。");
            lines.Add(new(line.ProductId, quantity));
        }
        var saved = await service.SaveBundleAsync(CurrentShop.Id, new(_editingId, Name, price, lines.ToArray()), ct);
        ct.ThrowIfCancellationRequested();
        var existing = Bundles.FirstOrDefault(bundle => bundle.Id == saved.Id);
        if (existing is null) Bundles.Insert(0, saved);
        else Bundles[Bundles.IndexOf(existing)] = saved;
        IsEditing = false;
        Message = "商品套餐已保存。";
        WeakReferenceMessenger.Default.Send(new eShop.ClientApp.Messages.ShopCatalogChangedMessage(CurrentShop.Id));
    }) : Task.CompletedTask;

    public Task DeleteAsync(ShopBundle bundle) => CanManage && Bundles.Contains(bundle) ? RunAsync(async ct =>
    {
        if (!await dialogs.ShowConfirmationAsync($"删除商品套餐「{bundle.Name}」？", "删除套餐", "删除", "取消")) return;
        ct.ThrowIfCancellationRequested();
        await service.DeleteBundleAsync(CurrentShop.Id, bundle.Id, ct);
        ct.ThrowIfCancellationRequested();
        Bundles.Remove(bundle);
        if (_editingId == bundle.Id) IsEditing = false;
        Message = "商品套餐已删除。";
    }) : Task.CompletedTask;
}
