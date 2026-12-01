using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using eShop.StoreCommerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.WebApp.Services.Commerce;

public sealed class WebStoreForms(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("eShop.WebApp.StoreIntent.v1");
    public string Protect(WebStoreScope scope, string purpose, long revision = 0, WebLineIdentity[]? lines = null,
        int product = 0, Guid productKey = default, StoreCheckoutRequest? checkout = null, Guid order = default, string? currency = null) =>
        protector.Protect(JsonSerializer.Serialize(new WebStoreIntent(scope.Subject, scope.ShopId, purpose, revision,
            DateTimeOffset.UtcNow.AddMinutes(30), lines, product, productKey, checkout, order, currency)));

    public WebStoreIntent Read(string? token, WebStoreScope scope, string purpose)
    {
        WebStoreIntent? intent;
        try
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 200_000) throw new CryptographicException();
            intent = JsonSerializer.Deserialize<WebStoreIntent>(protector.Unprotect(token));
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        { throw new WebWorkspaceException(HttpStatusCode.BadRequest, "页面凭据无效，请重新打开页面。"); }
        if (intent is null || intent.Subject != scope.Subject || intent.ShopId != scope.ShopId)
            throw new WebWorkspaceException(HttpStatusCode.Conflict, "账号或店铺已切换，请在当前店铺重新操作。");
        if (intent.Purpose != purpose || intent.Expires <= DateTimeOffset.UtcNow)
            throw new WebWorkspaceException(HttpStatusCode.Conflict, "页面已过期，请刷新核对最新状态。");
        return intent;
    }
}
