using System.Security.Claims;
using eShop.WebApp.Components;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

if (!Uri.TryCreate(System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_WEB"), UriKind.Absolute, out var web) ||
    !Uri.TryCreate(System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_API"), UriKind.Absolute, out var api) ||
    !web.IsLoopback || !api.IsLoopback)
    throw new InvalidOperationException("The repair browser fixture requires separate loopback origins.");

var bootstrap = System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_BOOTSTRAP")
    ?? throw new InvalidOperationException("The repair browser fixture requires a one-run login key.");
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ApplicationName = typeof(App).Assembly.GetName().Name,
    EnvironmentName = Environments.Development,
    WebRootPath = Path.GetFullPath("src/WebApp/wwwroot")
});
builder.WebHost.UseUrls(web.AbsoluteUri);
builder.WebHost.UseStaticWebAssets();
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["IdentityUrl"] = web.AbsoluteUri,
    ["PlatformApiUrl"] = api.AbsoluteUri,
    ["ServiceAgreementPreview:ApplianceRepairEnabled"] = "true",
    ["ServiceAgreementPreview:ApplianceRepairOrdersEnabled"] = "true",
    ["ServiceAgreementPreview:ApplianceRepairShopId"] = "1",
    ["ServiceAgreementPreview:HousingReferralEnabled"] = "true",
    ["ServiceAgreementPreview:HousingReferralOrdersEnabled"] = "true",
    ["ServiceAgreementPreview:HousingReferralShopId"] = "1"
});
builder.AddWebWorkspaceServices();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapGet("/fixture/ready", () => Results.Ok());
app.MapPost("/fixture/session", async (HttpContext http, FixtureLogin input) =>
{
    if (!string.Equals(input.Key, bootstrap, StringComparison.Ordinal) ||
        input.Role is not ("customer" or "merchant" or "reviewer" or "other" or "landlord"))
        return Results.NotFound();
    var token = System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_TOKEN_" + input.Role)
        ?? throw new InvalidOperationException("Missing fixture account.");
    var properties = new AuthenticationProperties();
    properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = token }]);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, input.Role)], CookieAuthenticationDefaults.AuthenticationScheme)),
        properties);
    return Results.NoContent();
});
app.Run();

internal sealed record FixtureLogin(string Role, string Key);
