using System.Text.Json;
using Microsoft.AspNetCore.Authentication;

namespace eShop.WebApp.Services.Workspace;

// Static SSR creates a fresh DI scope for every navigation and form POST. Never register as a singleton.
public sealed class WebWorkspaceContext(IHttpContextAccessor accessor, WebWorkspaceClient client, WebShopSelection selection)
{
    private Task<WebWorkspace>? loading;
    public Task<WebWorkspace> GetAsync() => loading ??= LoadAsync();

    private async Task<WebWorkspace> LoadAsync()
    {
        var http = accessor.HttpContext;
        if (http?.User.Identity?.IsAuthenticated != true) return new();
        if (http.Items[WebSessionEvents.AccountKey] is not WebAccount account) return new();
        var token = await http.GetTokenAsync("access_token");
        if (string.IsNullOrWhiteSpace(token)) return new();
        var ct = http.RequestAborted;
        var hasShops = account.Scopes.Contains("shops", StringComparer.Ordinal);
        const string scopeError = "登录授权尚未包含店铺功能，请重新登录。";
        var browsing = hasShops ? ReadAsync(() => client.ShopsAsync(false, token, ct)) : Task.FromResult<(WebShop[]?, string?)>((null, scopeError));
        var operations = hasShops ? ReadAsync(() => client.ShopsAsync(true, token, ct)) : Task.FromResult<(WebShop[]?, string?)>((null, scopeError));
        var maintenance = ReadAsync(() => client.MaintenanceAsync(token, ct));
        await Task.WhenAll(browsing, operations, maintenance);
        var (browseShops, browseError) = await browsing;
        var (operationShops, operationsError) = await operations;
        var (access, maintenanceError) = await maintenance;
        var selectedBrowse = selection.Read(http, ShopContextKind.Browse, account.Subject);
        // History keeps disabled shops reachable for the customer's existing orders.
        var wantsHistory = http.Request.Path.StartsWithSegments("/user/orders") ||
            http.Request.Path == "/shops" && WebLocalUrl.Normalize(http.Request.Query["returnUrl"]).StartsWith("/user/orders", StringComparison.Ordinal);
        if (hasShops && browseError is null && (wantsHistory || selectedBrowse.HasValue && !(browseShops ?? []).Any(s => s.Id == selectedBrowse)))
        {
            var (history, historyError) = await ReadAsync(() => client.HistoryShopsAsync(token, ct));
            if (historyError is not null) browseError = historyError;
            else browseShops = (browseShops ?? []).Concat((history ?? [])
                .Where(s => !(browseShops ?? []).Any(active => active.Id == s.Id)).Select(s => s with { HistoryOnly = true })).ToArray();
        }
        var allowedOperations = (operationShops ?? []).Where(shop => shop.CanOperate).ToArray();
        var ownedShops=allowedOperations.Where(shop=>shop.Role=="Owner"&&shop.CanManage).ToArray();
        if(operationsError is null&&ownedShops.Length>1)operationsError="店主名下店铺归属异常，请联系平台核对。";
        return new WebWorkspace
        {
            SignedIn = true, DisplayName = http.User.FindFirst("name")?.Value ?? "已登录用户",
            BrowseShops = browseShops ?? [], OperationShops = allowedOperations,
            BrowseShop = Resolve(ShopContextKind.Browse, browseShops ?? [], browseError),
            OperationShop = Resolve(ShopContextKind.Operations, allowedOperations, operationsError),
            IsPlatformAdmin = access?.Admin == true,
            IsPlatformFinance = access?.Admin == true || access?.Finance == true,
            IsCommunityCaptain = access?.Captain == true,
            BrowseError = browseError, OperationsError = operationsError, MaintenanceError = maintenanceError
        };

        WebShop? Resolve(ShopContextKind kind, WebShop[] shops, string? error)
        {
            if(kind==ShopContextKind.Operations){
                if(error is not null)return null;
                // The current backend directory is authoritative, even without a selection cookie.
                if(ownedShops.Length==1)return ownedShops[0];
            }
            var selected = selection.Read(http, kind, account.Subject);
            // A signed cookie is a preference only, never authorization. Validate current membership every request.
            var shop = selected.HasValue ? shops.FirstOrDefault(shop => shop.Id == selected.Value) : null;
            if (selected.HasValue && shop is null && error is null && !http.Response.HasStarted) selection.Clear(http, kind);
            return shop;
        }
    }

    private static async Task<(T? Value, string? Error)> ReadAsync<T>(Func<Task<T>> read) where T : class
    {
        try { return (await read(), null); }
        catch (WebWorkspaceException error) { return (null, error.Message); }
        catch (Exception error) when (error is HttpRequestException or JsonException or TaskCanceledException)
        { return (null, "暂时无法核验，请稍后刷新重试。"); }
    }
}
