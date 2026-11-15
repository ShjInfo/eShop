using System.Collections.ObjectModel;
using System.Globalization;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;
using eShop.Coupons;

namespace eShop.ClientApp.ViewModels;

public partial class ShopCouponsViewModel(
    ShopRegistrationService service, IDialogService dialogs, INavigationService navigation) : ViewModelBase(navigation)
{
    private CancellationTokenSource _lifetime = new();
    private int? _requestedShop;
    private long _editingId;

    public ObservableCollection<ShopCoupon> Coupons { get; } = [];
    public string[] DiscountModes { get; } = ["按百分比减价", "按固定金额减价"];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanManage))] private ShopDirectoryEntry _currentShop;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanManage))] private bool _isWorking;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _code = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _percentage = "";
    [ObservableProperty] private string _amount = "";
    [ObservableProperty] private bool _enabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPercentage))]
    [NotifyPropertyChangedFor(nameof(IsFixedAmount))]
    private int _discountMode;

    public bool CanManage => CurrentShop is not null && !IsWorking;
    public bool IsPercentage => DiscountMode == 0;
    public bool IsFixedAmount => DiscountMode == 1;

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
        => _requestedShop = query.TryGetValue("shopId", out var value) && int.TryParse(value?.ToString(), out var id) ? id : null;

    public override Task InitializeAsync() => RunAsync(async ct =>
    {
        CurrentShop = null;
        Coupons.Clear();
        IsEditing = false;
        var shops = (await service.GetStoreDirectoryAsync(true, ct)).Where(shop => shop.CanManage).ToArray();
        ct.ThrowIfCancellationRequested();
        var id = _requestedShop ?? CurrencyDisplayState.Current.LastShopId;
        CurrentShop = shops.FirstOrDefault(shop => shop.Id == id)
            ?? (!_requestedShop.HasValue && shops.Length == 1 ? shops[0] : null);
        if (CurrentShop is null)
        {
            Message = "请先进入要管理的店铺，再打开优惠券管理。";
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
        var result = await service.GetCouponsAsync(CurrentShop.Id, ct);
        ct.ThrowIfCancellationRequested();
        Coupons.Clear();
        foreach (var coupon in result) Coupons.Add(coupon);
    }

    [RelayCommand]
    private Task RefreshAsync() => CanManage ? RunAsync(LoadAsync) : Task.CompletedTask;

    [RelayCommand]
    private void Edit(ShopCoupon coupon)
    {
        if (!CanManage) return;
        _editingId = coupon?.Id ?? 0;
        Code = coupon?.Code ?? "";
        Name = coupon?.Name ?? "";
        Enabled = coupon?.Enabled ?? true;
        DiscountMode = coupon?.IsPercentage == false ? 1 : 0;
        var discount = coupon?.Discount.ToString(CultureInfo.CurrentCulture) ?? "";
        Percentage = IsPercentage ? discount : "";
        Amount = IsFixedAmount ? discount : "";
        Message = "";
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit() => IsEditing = false;

    [RelayCommand]
    private Task SaveAsync() => CanManage && IsEditing ? RunAsync(async ct =>
    {
        if ((!IsPercentage && !IsFixedAmount) || !decimal.TryParse(IsPercentage ? Percentage : Amount, out var discount))
            throw new ArgumentException("请输入有效的优惠百分比或减价金额。");
        var saved = await service.SaveCouponAsync(CurrentShop.Id, new(_editingId, Code, Name, IsPercentage, discount, Enabled), ct);
        ct.ThrowIfCancellationRequested();
        var existing = Coupons.FirstOrDefault(coupon => coupon.Id == saved.Id);
        if (existing is null) Coupons.Insert(0, saved);
        else Coupons[Coupons.IndexOf(existing)] = saved;
        IsEditing = false;
        Message = "优惠券已保存。";
    }) : Task.CompletedTask;

    public Task DeleteAsync(ShopCoupon coupon) => CanManage && Coupons.Contains(coupon) ? RunAsync(async ct =>
    {
        if (!await dialogs.ShowConfirmationAsync($"删除优惠券「{coupon.Name}」？", "删除优惠券", "删除", "取消")) return;
        ct.ThrowIfCancellationRequested();
        await service.DeleteCouponAsync(CurrentShop.Id, coupon.Id, ct);
        ct.ThrowIfCancellationRequested();
        Coupons.Remove(coupon);
        if (_editingId == coupon.Id) IsEditing = false;
        Message = "优惠券已删除。";
    }) : Task.CompletedTask;
}
