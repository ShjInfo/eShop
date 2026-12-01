using System.Text.Json;
using System.Text.Json.Nodes;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Maintenance;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace eShop.WebApp.Services.Workspace;

public static class WebWorkspaceEndpoints
{
    public static void MapWebWorkspace(this WebApplication app)
    {
        app.MapGet("/user/login", (string? returnUrl, bool? switchAccount, HttpContext http, WebShopSelection selection) =>
        {
            selection.ClearAll(http);
            return Results.Challenge(new OpenIdConnectChallengeProperties
            {
                RedirectUri = WebLocalUrl.Normalize(returnUrl), Prompt = switchAccount == true ? "login" : null
            }, [OpenIdConnectDefaults.AuthenticationScheme]);
        }).AllowAnonymous();

        app.MapPost("/user/logout", async (HttpContext http, IAntiforgery antiforgery, LogOutService logout) =>
        {
            if (!await ValidFormAsync(http, antiforgery)) return Results.BadRequest("页面已过期，请刷新后重新退出。");
            await logout.LogOutAsync(http);
            return Results.Empty;
        }).RequireAuthorization();

        app.MapPost("/maintenance/life-tips/visibility", async (HttpContext http, IAntiforgery antiforgery,
            WebMaintenanceService maintenance, WebStoreForms forms, WebStoreContext account, WebStoreClient client) =>
        {
            if (!await ValidFormAsync(http, antiforgery)) return Results.BadRequest("页面已过期，请刷新后重试。");
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var id = form["id"].ToString();
            if (id.Length is < 1 or > 64 || !id.All(c => char.IsAsciiLetterLower(c) || c == '-') ||
                !bool.TryParse(form["published"], out var published)) return Results.BadRequest();
            try
            {
                await maintenance.Scope("life-tips");
                forms.Read(form["token"], account.Account(), $"life-tip:{id}:{published}");
                await client.MaintenanceAsync($"api/platform/life-tips/{id}", HttpMethod.Put, new JsonObject { ["published"] = published });
                return Results.LocalRedirect("/maintenance/life-tips?saved=true");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception failure) when (failure is HttpRequestException or JsonException or TaskCanceledException)
            { return Results.Problem("暂时无法更新贴士，请稍后重试。", statusCode: 503); }
        }).RequireAuthorization();

        // Authentication resumes a request with GET, and browser history can revisit a POST URL.
        // Resume public browsing only; changing a shop still requires the validated POST below.
        app.MapGet("/context/shop", (string? returnUrl) =>
            Results.LocalRedirect(WebLocalUrl.Normalize(returnUrl, "/"))).AllowAnonymous();
        app.MapPost("/context/shop/leave",async(HttpContext http,IAntiforgery antiforgery,WebShopSelection selection)=>{
            if(!await ValidFormAsync(http,antiforgery))return Results.BadRequest("页面已过期，请刷新后再退店。");
            selection.Clear(http,ShopContextKind.Browse);
            return Results.LocalRedirect("/");
        }).RequireAuthorization();

        app.MapPost("/context/shop", async (HttpContext http, IAntiforgery antiforgery,
            WebWorkspaceContext workspace, WebShopSelection selection, WebWorkspaceClient client) =>
        {
            if (!await ValidFormAsync(http, antiforgery)) return Results.BadRequest("页面已过期，请刷新后重试。");
            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            if (!Enum.TryParse<ShopContextKind>(form["kind"], true, out var kind) || !Enum.IsDefined(kind))
                return Results.BadRequest("请选择有效的店铺场景。");
            var returnUrl = WebLocalUrl.Normalize(form["returnUrl"], kind == ShopContextKind.Operations ? "/operations" : "/profile");
            if (form["shopId"] == "")
            {
                selection.Clear(http, kind);
                return Results.LocalRedirect(returnUrl);
            }
            if (!int.TryParse(form["shopId"], out var id) || id <= 0) return Results.BadRequest("请选择有效的店铺。");
            var state = await workspace.GetAsync();
            if (!state.SignedIn) return Results.Unauthorized();
            if ((kind == ShopContextKind.Operations ? state.OperationsError : state.BrowseError) is { } error)
                return Results.Problem(detail: error, statusCode: StatusCodes.Status503ServiceUnavailable);
            var shop = state.FindAllowed(kind, id);
            if (shop is null && kind == ShopContextKind.Browse && returnUrl.StartsWith("/user/orders", StringComparison.Ordinal))
            {
                try { shop = (await client.HistoryShopsAsync((await http.GetTokenAsync("access_token"))!, http.RequestAborted)).FirstOrDefault(s => s.Id == id); }
                catch (Exception failure) when (failure is WebWorkspaceException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
                { return Results.Problem(detail: "暂时无法核验历史店铺，请稍后重试。", statusCode: 503); }
            }
            if (shop is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (kind == ShopContextKind.Operations)
            {
                try
                {
                    var capability = await client.CapabilitiesAsync(id, (await http.GetTokenAsync("access_token"))!, http.RequestAborted);
                    if (capability.Role != shop.Role) return Results.Problem(detail: "店铺权限已变更，请刷新后重新选择。", statusCode: 409);
                }
                catch (WebWorkspaceException failure)
                { return Results.Problem(detail: failure.Message, statusCode: (int)failure.Status); }
                catch (HttpRequestException)
                { return Results.Problem(detail: "暂时无法核验店铺状态，请刷新后重试。", statusCode: 503); }
                catch (Exception failure) when (failure is System.Text.Json.JsonException or TaskCanceledException)
                { return Results.Problem(detail: "暂时无法核验店铺状态，请刷新后重试。", statusCode: 503); }
            }
            selection.Write(http, kind, WebLocalUrl.Subject(http.User), id);
            return Results.LocalRedirect(returnUrl);
        }).RequireAuthorization();
    }

    private static async Task<bool> ValidFormAsync(HttpContext http, IAntiforgery antiforgery)
    {
        if (!http.Request.HasFormContentType) return false;
        try { await antiforgery.ValidateRequestAsync(http); return true; }
        catch (AntiforgeryValidationException) { return false; }
    }
}
