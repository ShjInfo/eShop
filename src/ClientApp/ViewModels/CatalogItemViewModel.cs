using CommunityToolkit.Mvvm.Messaging;
using eShop.ClientApp.Messages;
using eShop.ClientApp.Models.Basket;
using eShop.ClientApp.Models.Catalog;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.AppEnvironment;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class CatalogItemViewModel : ViewModelBase
{
    private readonly IAppEnvironmentService _appEnvironmentService;
    private Func<Task> _addAction;
    private CatalogItem _observedItem;
    private bool _observing = true;
    public IReadOnlyList<CatalogPromotionDetail> PromotionDetails => CatalogItem?.GetPromotionDetails(
        amount => Services.Theme.CurrencyDisplayState.Current.Format(amount)) ?? [];
    [ObservableProperty] private string _message = "";

    [ObservableProperty] private CatalogItem _catalogItem;

    public CatalogItemViewModel(IAppEnvironmentService appEnvironmentService, INavigationService navigationService) :
        base(navigationService)
    {
        _appEnvironmentService = appEnvironmentService;
    }

    public override void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        base.ApplyQueryAttributes(query);

        CatalogItem = query.ValueAs<CatalogItem>("CatalogItem");
        _addAction = query.TryGetValue("AddAction", out var action) ? action as Func<Task> : null;
    }

    partial void OnCatalogItemChanged(CatalogItem value)
    {
        if (_observedItem is not null) _observedItem.PropertyChanged -= ItemChanged;
        _observedItem = _observing ? value : null;
        if (_observedItem is not null) _observedItem.PropertyChanged += ItemChanged;
        OnPropertyChanged(nameof(PromotionDetails));
    }
    public void ActivateDetails() { _observing = true; OnCatalogItemChanged(CatalogItem); }
    public void DeactivateDetails() { _observing = false; OnCatalogItemChanged(CatalogItem); }
    public void RefreshPromotionDetails() => OnPropertyChanged(nameof(PromotionDetails));
    private void ItemChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(CatalogItem.BenefitTags) or nameof(CatalogItem.Variants))
            OnPropertyChanged(nameof(PromotionDetails));
    }

    [RelayCommand]
    private async Task AddCatalogItemAsync()
    {
        if (CatalogItem is null)
        {
            return;
        }
        if (_addAction is not null)
        {
            await _addAction();
            return;
        }
        if (CatalogItem.ShopId > 0 || CatalogItem.Bundle is not null)
        {
            Message = "请返回所属店铺的商品列表重新打开详情后加购。";
            return;
        }

        var basket = await _appEnvironmentService.BasketService.GetBasketAsync();
        if (basket is not null)
        {
            basket.AddItemToBasket(
                new BasketItem
                {
                    ProductId = CatalogItem.Id,
                    ProductKey = CatalogItem.ProductKey,
                    ShopKey = CatalogItem.ShopKey,
                    ShopId = CatalogItem.ShopId,
                    ProductName = CatalogItem.Name,
                    PictureUrl = CatalogItem.PictureUri,
                    UnitPrice = CatalogItem.Price,
                    Quantity = 1
                });

            var basketUpdate = await _appEnvironmentService.BasketService.UpdateBasketAsync(basket);

            WeakReferenceMessenger.Default
                .Send(new ProductCountChangedMessage(basketUpdate.ItemCount));

            await NavigationService.PopAsync();
        }
    }

    [RelayCommand]
    private async Task DismissAsync()
    {
        await NavigationService.PopAsync();
    }
}
