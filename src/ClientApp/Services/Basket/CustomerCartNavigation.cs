namespace eShop.ClientApp.Services.Basket;

public static class CustomerCartNavigation
{
    public const string Route = "CustomerCart";
    public static Task OpenAsync(INavigationService navigation) => navigation.NavigateToAsync(Route);
}
