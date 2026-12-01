using eShop.ClientApp.Services.Diagnostics;
using eShop.ClientApp.Services.Settings;

namespace eShop.ClientApp.Services;

public class MauiNavigationService : INavigationService
{
    private readonly ISettingsService _settingsService;
    private readonly SemaphoreSlim _navigationLock = new(1, 1);
    private readonly ClientErrorLogStore _errorLogStore;

    public MauiNavigationService(ISettingsService settingsService, ClientErrorLogStore errorLogStore)
    {
        _settingsService = settingsService;
        _errorLogStore = errorLogStore;
    }

    public async Task InitializeAsync()
    {
        var userToken = await _settingsService.GetUserTokenAsync();
        var isAuthenticated = userToken is not null &&
                              !string.Equals(userToken.RefreshToken, "guest", StringComparison.OrdinalIgnoreCase) &&
                              (!string.IsNullOrWhiteSpace(userToken.AccessToken) || !string.IsNullOrWhiteSpace(userToken.RefreshToken));

        SetAuthenticationState(isAuthenticated);
    }

    public void SetAuthenticationState(bool isAuthenticated)
    {
        void ApplyState() => (Shell.Current as AppShell)?.SetAuthenticationState(isAuthenticated);

        if (MainThread.IsMainThread)
        {
            ApplyState();
        }
        else
        {
            MainThread.BeginInvokeOnMainThread(ApplyState);
        }
    }

    public Task NavigateToAsync(string route, IDictionary<string, object> routeParameters = null)
    {
        if(route=="Basket")return Basket.CustomerCartNavigation.OpenAsync(this);
        return NavigateAsync(
            shell =>
            {
                var shellNavigation = new ShellNavigationState(route);
                if (routeParameters is not null && route is "//Main/Catalog" or "//Main/Profile" or "ShopCatalogItem" or "ViewCatalogItem")
                {
                    // Catalog selections are commands, not retained state to replay after closing a shop.
                    var once = new ShellNavigationQueryParameters();
                    foreach (var pair in routeParameters) once.Add(pair.Key, pair.Value);
                    return shell.GoToAsync(shellNavigation, once);
                }
                return routeParameters != null
                    ? shell.GoToAsync(shellNavigation, routeParameters)
                    : shell.GoToAsync(shellNavigation);
            }, route);
    }

    public Task PopAsync()
    {
        return NavigateAsync(shell => shell.GoToAsync(".."), "..");
    }

    private async Task NavigateAsync(Func<Shell, Task> navigation, string route)
    {
        await _navigationLock.WaitAsync();
        try
        {
            await MainThread.InvokeOnMainThreadAsync(
                async () =>
                {
                    var shell = Shell.Current ?? throw new InvalidOperationException("Shell is not available yet.");
                    await navigation(shell);
                });
        }
        catch (Exception ex)
        {
            _ = _errorLogStore.AddAsync(ex, $"Navigation:{route}");
            System.Diagnostics.Debug.WriteLine($"[Navigation] Failed to navigate to '{route}': {ex}");

            try
            {
                await MainThread.InvokeOnMainThreadAsync(
                    async () =>
                    {
                        if (Shell.Current is { } shell)
                        {
                            await shell.DisplayAlertAsync("页面打开失败", "请稍后重试。调试输出中包含详细错误。", "确定");
                        }
                    });
            }
            catch (Exception alertException)
            {
                System.Diagnostics.Debug.WriteLine($"[Navigation] Could not show the navigation error: {alertException}");
            }
        }
        finally
        {
            _navigationLock.Release();
        }
    }
}
