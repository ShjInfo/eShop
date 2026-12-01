using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

// Promotions edit the same configuration used by product cards and server-side cart pricing.
public partial class ShopPromotionsViewModel(IShopWorkspaceService service, INavigationService navigation) : ViewModelBase(navigation)
{
    private CancellationTokenSource _lifetime = new();
    private int? _requestedShop;
    private int _page;
    private string _appliedSearch = "";
    public string Section { get; private set; } = "shop-limited-discounts";
    public string DiscoveryGuidance=>eShop.LocalDiscovery.LocalDiscoveryMerchantGuidance.ForSection(Section);
    [ObservableProperty]private bool _showDiscoveryGuidance;
    [RelayCommand]private void ToggleDiscoveryGuidance()=>ShowDiscoveryGuidance=!ShowDiscoveryGuidance;
    public ObservableCollection<ShopProduct> Products { get; } = [];
    public ObservableCollection<ProductQuantityPriceDraft> Tiers { get; } = [];
    public string[] OfferModes { get; } = ["限折（填写折数）", "直降（减价金额）", "免单（减价100%）"];
    public string[] TrialModes { get; } = ["不参与", "先尝后买", "满意后付款"];
    [ObservableProperty] private string _pageTitle = "促销活动";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanManage))] private ShopDirectoryEntry _currentShop;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanManage))] private bool _isWorking;
    [ObservableProperty] private bool _hasNext;
    [ObservableProperty] private bool _hasPrevious;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private ShopProduct _editingProduct;
    [ObservableProperty] private bool _allowsCoupons;
    [ObservableProperty] private bool _hasOffer;
    [ObservableProperty] private int _offerMode;
    [ObservableProperty] private string _discount = "";
    [ObservableProperty] private DateTime? _startDate;
    [ObservableProperty] private TimeSpan? _startTime;
    [ObservableProperty] private DateTime? _endDate;
    [ObservableProperty] private TimeSpan? _endTime;
    [ObservableProperty] private int _trialMode;
    [ObservableProperty] private string _trialTerms = "";
    [ObservableProperty] private bool _hasLottery;
    [ObservableProperty] private string _lotteryTerms = "";
    public bool CanManage => CurrentShop?.CanManage == true && !IsWorking;

    [RelayCommand] private Task ManageCouponsAsync() => CanManage
        ? NavigationService.NavigateToAsync("ShopCoupons", new Dictionary<string, object> { ["shopId"] = CurrentShop.Id }) : Task.CompletedTask;
    [RelayCommand] private Task ManageBundlesAsync() => CanManage
        ? NavigationService.NavigateToAsync("ShopBundles", new Dictionary<string, object> { ["shopId"] = CurrentShop.Id, ["section"] = "shop-promotion-bundles" }) : Task.CompletedTask;

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _requestedShop = query.TryGetValue("shopId", out var value) && int.TryParse(value?.ToString(), out var id) ? id : null;
        Section = query.TryGetValue("section", out var section) ? section?.ToString() ?? Section : Section;
        OnPropertyChanged(nameof(DiscoveryGuidance));
        PageTitle = Section switch
        {
            "shop-full-reductions" => "满减活动（满件阶梯价）", "shop-direct-discounts" => "直降活动",
            "shop-free-offers" => "免单活动", "shop-offer-previews" => "活动预告",
            "shop-trials" => "尝 · 试用活动", "shop-lotteries" => "奖 · 购买抽奖活动", _ => "限时折扣"
        };
    }

    public override Task InitializeAsync() => RunAsync(async ct =>
    {
        IsEditing = false; EditingProduct = null; Products.Clear(); CurrentShop = null;
        var shops = (await service.GetStoreDirectoryAsync(true, ct)).Where(shop => shop.CanManage).ToArray();
        ct.ThrowIfCancellationRequested();
        var id = _requestedShop ?? CurrencyDisplayState.Current.LastShopId;
        CurrentShop = shops.FirstOrDefault(shop => shop.Id == id) ?? (!_requestedShop.HasValue && shops.Length == 1 ? shops[0] : null);
        if (CurrentShop is null) { Message = "请先进入要管理的店铺，再配置促销活动。"; return; }
        _page = 0; _appliedSearch = "";
        await LoadAsync(ct);
    });

    public void Stop() => _lifetime.Cancel();
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsWorking) return;
        if (_lifetime.IsCancellationRequested) { _lifetime.Dispose(); _lifetime = new(); }
        var ct = _lifetime.Token;
        IsWorking = true; Message = "";
        try { await action(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) { Message = error.Message; }
        finally { IsWorking = false; }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var page = await service.GetStoreProductsAsync(CurrentShop.Id, true, _page, _appliedSearch, ct);
        ct.ThrowIfCancellationRequested();
        Products.Clear(); foreach (var product in page.Data) Products.Add(product);
        HasNext = (page.PageIndex + 1L) * Math.Max(1, page.PageSize) < page.Count;
        HasPrevious = page.PageIndex > 0;
        IsEditing = false; EditingProduct = null;
    }
    [RelayCommand] private Task SearchProductsAsync() => CanManage ? RunAsync(async ct =>
    { _page = 0; _appliedSearch = Search?.Trim() ?? ""; await LoadAsync(ct); }) : Task.CompletedTask;
    [RelayCommand] private Task NextAsync() => CanManage && HasNext ? RunAsync(async ct =>
    { _page++; await LoadAsync(ct); }) : Task.CompletedTask;
    [RelayCommand] private Task PreviousAsync() => CanManage && HasPrevious ? RunAsync(async ct =>
    { _page--; await LoadAsync(ct); }) : Task.CompletedTask;

    [RelayCommand]
    private void Edit(ShopProduct product)
    {
        if (!CanManage || product is null || !Products.Contains(product)) return;
        EditingProduct = product;
        var config = product.Variants;
        var offer = config?.Offer;
        AllowsCoupons = config?.AllowsCoupons ?? true;
        HasOffer = offer is not null;
        OfferMode = offer?.IsPercentage == false ? 1 : offer?.Discount == 100 ? 2 : 0;
        if (offer is null) OfferMode = Section == "shop-direct-discounts" ? 1 : Section == "shop-free-offers" ? 2 : 0;
        Discount = offer is null ? "" : (offer.IsPercentage ? (100 - offer.Discount) / 10 : offer.Discount).ToString(CultureInfo.CurrentCulture);
        var start = offer?.StartsAt.ToLocalTime() ?? (Section == "shop-offer-previews" ? DateTimeOffset.Now.AddDays(1) : DateTimeOffset.Now);
        var end = offer?.EndsAt.ToLocalTime() ?? start.AddDays(1);
        StartDate = start.Date; StartTime = new(start.Hour, start.Minute, 0);
        EndDate = end.Date; EndTime = new(end.Hour, end.Minute, 0);
        Tiers.Clear(); foreach (var tier in config?.QuantityPrices ?? []) Tiers.Add(new()
        { MinimumQuantity = tier.MinimumQuantity.ToString(CultureInfo.CurrentCulture), UnitPrice = tier.UnitPrice.ToString(CultureInfo.CurrentCulture) });
        TrialMode = config?.TrialMode == "TryBeforeBuying" ? 1 : config?.TrialMode == "PayWhenSatisfied" ? 2 : 0;
        TrialTerms = config?.TrialTerms ?? ""; HasLottery = config?.HasPurchaseLottery == true; LotteryTerms = config?.LotteryTerms ?? "";
        IsEditing = true; Message = "";
    }

    [RelayCommand] private void CancelEdit() { IsEditing = false; EditingProduct = null; }
    [RelayCommand] private void AddTier() { if (CanManage && IsEditing && Tiers.Count < 100) Tiers.Add(new()); }
    [RelayCommand] private void RemoveTier(ProductQuantityPriceDraft tier) { if (CanManage) Tiers.Remove(tier); }

    private static decimal ReadAmount(string value)
    {
        if (!decimal.TryParse(value, out var amount) || amount < 0 || amount > 99999999999999.9999m || decimal.Round(amount, 4) != amount)
            throw new ArgumentException("金额须为非负数，最多保留4位小数。");
        return amount;
    }
    private static DateTimeOffset Instant(DateTime? date, TimeSpan? time)
    {
        if (date is null || time is null) throw new ArgumentException("请填写活动开始和结束日期、时间。");
        var value = DateTime.SpecifyKind(date.Value.Date + time.Value, DateTimeKind.Unspecified);
        var zone = TimeZoneInfo.Local;
        if (zone.IsInvalidTime(value) || zone.IsAmbiguousTime(value)) throw new ArgumentException("活动时间无效，请重新选择。");
        return new DateTimeOffset(value, zone.GetUtcOffset(value)).ToUniversalTime();
    }

    [RelayCommand]
    private Task SaveAsync() => CanManage && IsEditing && EditingProduct is not null ? RunAsync(async ct =>
    {
        ShopProductOffer offer = null;
        if (HasOffer)
        {
            var start = Instant(StartDate, StartTime); var end = Instant(EndDate, EndTime);
            if (start >= end) throw new ArgumentException("活动结束时间必须晚于开始时间。");
            if (OfferMode is < 0 or > 2) throw new ArgumentException("请选择有效的优惠方式。");
            var input = OfferMode == 2 ? 0 : ReadAmount(Discount);
            if (OfferMode == 0 && (input < 0 || input >= 10) || OfferMode == 1 && input <= 0)
                throw new ArgumentException("折数须小于10（如8表示8折）；直降金额须大于0。");
            offer = new(OfferMode != 1, OfferMode == 1 ? input : OfferMode == 2 ? 100 : 100 - input * 10, start, end);
        }
        var tiers = Tiers.Select(row => int.TryParse(row.MinimumQuantity, out var quantity) && quantity >= 2
            ? new ShopQuantityPrice(quantity, ReadAmount(row.UnitPrice)) : throw new ArgumentException("满件起购数量须为大于1的整数。")).ToArray();
        if (tiers.Select(row => row.MinimumQuantity).Distinct().Count() != tiers.Length)
            throw new ArgumentException("满件起购数量不能重复。");
        if (TrialMode is < 0 or > 2) throw new ArgumentException("请选择有效的尝活动方式。");
        var trialTerms = TrialTerms?.Trim() ?? ""; var lotteryTerms = LotteryTerms?.Trim() ?? "";
        if (trialTerms.Length > 2000 || lotteryTerms.Length > 2000 || TrialMode != 0 && trialTerms.Length == 0 || HasLottery && lotteryTerms.Length == 0)
            throw new ArgumentException("启用尝、奖活动须填写完整规则，规则最多2000字。");
        // Re-read the product to preserve unrelated edits, attributes, inventory and publication state.
        var current = (await service.GetStoreProductsAsync(CurrentShop.Id, true, 0, null, ct, null, null, null, null, EditingProduct.Id)).Data
            .SingleOrDefault(row => row.Id == EditingProduct.Id) ?? throw new InvalidOperationException("商品已不存在，请刷新列表。");
        ct.ThrowIfCancellationRequested();
        current.Variants = (current.Variants ?? new([], [])) with
        {
            Offer = offer, QuantityPrices = tiers.OrderBy(row => row.MinimumQuantity).ToArray(), AllowsCoupons = AllowsCoupons,
            TrialMode = TrialMode == 1 ? "TryBeforeBuying" : TrialMode == 2 ? "PayWhenSatisfied" : "None",
            TrialTerms = trialTerms, HasPurchaseLottery = HasLottery, LotteryTerms = lotteryTerms
        };
        var saved = await service.SaveStoreProductAsync(CurrentShop.Id, current, ct);
        ct.ThrowIfCancellationRequested();
        var index = Products.IndexOf(EditingProduct); if (index >= 0) Products[index] = saved;
        EditingProduct = saved;
        CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(
            new eShop.ClientApp.Messages.ShopCatalogChangedMessage(CurrentShop.Id));
        Message = "活动及价格配置已保存。商品基础价保持不变，后端按数量、规格和活动时间重新计算优惠价。";
    }) : Task.CompletedTask;
}
