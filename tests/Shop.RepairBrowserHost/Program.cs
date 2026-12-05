using System.Security.Claims;
using eShop.WebApp.Components;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

if (!Uri.TryCreate(System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_WEB"), UriKind.Absolute, out var web) ||
    !Uri.TryCreate(System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_API"), UriKind.Absolute, out var api) ||
    !web.IsLoopback || !api.IsLoopback)
    throw new InvalidOperationException("The repair browser fixture requires separate loopback origins.");

var bootstrap = System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_BOOTSTRAP")
    ?? throw new InvalidOperationException("The repair browser fixture requires a one-run login key.");
var listingWorkspace = System.Environment.GetEnvironmentVariable("LISTING_FIXTURE_WORKSPACE") == "1";
var information = Environment.GetEnvironmentVariable("LISTING_FIXTURE_INFORMATION") == "1";
var rental = Environment.GetEnvironmentVariable("REPAIR_FIXTURE_RENTAL") == "1";
var orderWitness = Environment.GetEnvironmentVariable("REPAIR_FIXTURE_ORDER_WITNESS") == "1";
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
    ["LocalCommerce:ListingsEnabled"] = information ? "true" : "false",
    ["ServiceAgreementPreview:ApplianceRepairEnabled"] = "true",
    ["ServiceAgreementPreview:ApplianceRepairOrdersEnabled"] = "true",
    ["ServiceAgreementPreview:ApplianceRepairShopId"] = "1",
    ["ServiceAgreementPreview:SampleServiceShopId"] = "1",
    ["ServiceAgreementPreview:ApplianceInspectionDraftKey"] = System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_INSPECTION_DRAFT"),
    ["ServiceAgreementPreview:HousingReferralEnabled"] = "true",
    ["ServiceAgreementPreview:HousingReferralOrdersEnabled"] = "true",
    ["ServiceAgreementPreview:HousingReferralShopId"] = "1"
});
if (information) builder.Configuration["CatalogUrl"] = api.AbsoluteUri;
if (orderWitness) builder.Configuration["LocalCommerce:RepairOrderWitnessEnabled"]="true";
builder.AddWebWorkspaceServices();
if (rental) RentalWitnessFixture.Configure(builder);
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    if (!listingWorkspace && !rental) return;
    options.Events.OnValidatePrincipal = context =>
    {
        if (context.Principal?.FindFirst("sub")?.Value is { } role &&
            (rental || Guid.TryParse(Environment.GetEnvironmentVariable("REPAIR_FIXTURE_PERSON_" + role), out _)))
        {
            Guid.TryParse(Environment.GetEnvironmentVariable("REPAIR_FIXTURE_PERSON_" + role), out var person);
            context.HttpContext.Items[WebSessionEvents.AccountKey] = new WebAccount(
                orderWitness && person!=Guid.Empty ? person.ToString("D") : role, person, ["Registered"],
                role == "merchant" ? ["shops"] : [], true);
        }
        return Task.CompletedTask;
    };
});
if (listingWorkspace)
{
    builder.Services.AddHttpClient("WebPlatform").ConfigurePrimaryHttpMessageHandler(() => new ListingFixtureDirectory());
    builder.Services.AddHttpClient("WebCommerce").AddHttpMessageHandler(() => new ListingFixtureOrderDirectory());
}
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
if (listingWorkspace||orderWitness) app.MapListingExtras();
if (orderWitness)
{
    app.MapWebChats();
}
if (rental) RentalWitnessFixture.Map(app, bootstrap);
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapGet("/fixture/ready", () => Results.Ok());
app.MapPost("/fixture/session", async (HttpContext http, FixtureLogin input) =>
{
    if (!string.Equals(input.Key, bootstrap, StringComparison.Ordinal) ||
        input.Role is not ("customer" or "merchant" or "reviewer" or "other" or "landlord" or "careworker" or "pickup"))
        return Results.NotFound();
    var token = System.Environment.GetEnvironmentVariable("REPAIR_FIXTURE_TOKEN_" + input.Role)
        ?? throw new InvalidOperationException("Missing fixture account.");
    var properties = new AuthenticationProperties();
    properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = token }]);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, input.Role), new Claim("sub", input.Role)], CookieAuthenticationDefaults.AuthenticationScheme)),
        properties);
    return Results.NoContent();
});
app.Run();

internal sealed record FixtureLogin(string Role, string Key);

// Only the directory is synthetic here. Gallery and draft calls still go to the hosted shop fixture.
internal sealed class ListingFixtureDirectory : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        var reply = path switch
        {
            "/api/shops/directory" => DirectoryResponse(true),
            "/api/community-captains/access" => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new WebMaintenanceAccess(false, false))
            },
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
        };
        return Task.FromResult(reply);
    }

    internal static HttpResponseMessage DirectoryResponse(bool merchant) => new(System.Net.HttpStatusCode.OK)
    {
        Content = System.Net.Http.Json.JsonContent.Create(new[]
        {
            new WebShop(1, merchant ? "隔离成人技能店" : "隔离验收店铺", merchant ? "教培" : "服务", "隔离场地", merchant,
                Role: merchant ? "Owner" : null)
        })
    };
}

internal sealed class ListingFixtureOrderDirectory : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        request.Method == HttpMethod.Get && request.RequestUri?.PathAndQuery == "/api/shops/directory?history=true"
            ? Task.FromResult(ListingFixtureDirectory.DirectoryResponse(false))
            : base.SendAsync(request, ct);
}
