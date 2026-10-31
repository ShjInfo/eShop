namespace eShop.ClientApp.Services;

public interface INavigationService
{
    Task InitializeAsync();

    void SetAuthenticationState(bool isAuthenticated);

    Task NavigateToAsync(string route, IDictionary<string, object> routeParameters = null);

    Task PopAsync();
}
