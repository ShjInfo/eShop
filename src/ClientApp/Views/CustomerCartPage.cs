using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Basket;
using eShop.ClientApp.Services.Identity;

namespace eShop.ClientApp.Views;

public sealed class CustomerCartPage : ContentPage
{
    private readonly CustomerCartViewModel _cart;

    public CustomerCartPage(CustomerCartReader reader, INavigationService navigation, CustomerContext customers)
    {
        Title = "购物车";
        _cart = new CustomerCartViewModel(reader, navigation, customers);
        Content = new ScrollView
        {
            Content = new CustomerCartView(_cart, initializeOnLoad: false) { Margin = new Thickness(16, 8) }
        };
        TaskPageNavigation.Attach(this, fallback: "//Main/Catalog", fullscreen: false);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _cart.InitializeAsync();
    }

    protected override void OnDisappearing()
    {
        _cart.Stop();
        base.OnDisappearing();
    }

    protected override bool OnBackButtonPressed() => TaskPageNavigation.HandleSystemBack(this) || base.OnBackButtonPressed();
}
