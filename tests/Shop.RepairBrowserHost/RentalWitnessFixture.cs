using System.Security.Claims;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;

internal static class RentalWitnessFixture
{
    private static readonly Guid Draft = Guid.NewGuid();
    private static readonly Guid District = Guid.NewGuid();
    private static readonly Guid Captain = Guid.NewGuid();
    private static bool OrderWitness => Environment.GetEnvironmentVariable("REPAIR_FIXTURE_ORDER_WITNESS")=="1";
    private static string Subject(string role) => OrderWitness
        ?Environment.GetEnvironmentVariable("REPAIR_FIXTURE_PERSON_"+role)!:role;
    private static string AccessToken(string role) => OrderWitness
        ?Environment.GetEnvironmentVariable("REPAIR_FIXTURE_TOKEN_"+role)!:role;

    internal static void Configure(WebApplicationBuilder builder)
    {
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("REPAIR_FIXTURE_RENTAL_ROOT")!);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ServiceAgreementPreview:SigningSimulationDraft"] = Draft.ToString("D"),
            ["ServiceAgreementPreview:RentalReceiptDirectory"] = Path.Combine(root, "receipts"),
            ["ServiceAgreementPreview:RentalAccounts:ShopId"] = "1",
            ["ServiceAgreementPreview:RentalAccounts:Customer"] = Subject("customer"),
            ["ServiceAgreementPreview:RentalAccounts:Merchant"] = Subject("merchant"),
            ["ServiceAgreementPreview:RentalAccounts:Reviewer"] = Subject("reviewer"),
            ["ServiceAgreementPreview:RentalAccounts:CaptainDistrictId"] = District.ToString("D"),
            ["ServiceAgreementPreview:RentalAccounts:PlatformWitnessRequired"] = OrderWitness ? "true" : "false",
            ["ServiceAgreementPreview:RentalSandbox:ShopKey"] = Guid.NewGuid().ToString("D"),
            ["ServiceAgreementPreview:RentalSandbox:TestReplyProfile"] = "AlipayBalance",
            ["ServiceAgreementPreview:RentalSandbox:ConnectionString"] = Environment.GetEnvironmentVariable("REPAIR_FIXTURE_RENTAL_DB"),
            ["ServiceAgreementPreview:RentalSandbox:KeyDirectory"] = Path.Combine(root, "keys"),
            ["ServiceAgreementPreview:RentalSandbox:KeyBackupDirectory"] = Path.Combine(root, "backup")
        });
        foreach (var client in new[] { "WebPlatform", "WebCommerce" })
            builder.Services.AddHttpClient(client).ConfigurePrimaryHttpMessageHandler(() => new RentalDistrictFixture());
    }

    internal static void Map(WebApplication app, string bootstrap)
    {
        app.MapRentalParticipantSimulation();
        var store = RentalSimulationStore.Open(app.Configuration, app.Environment)
            ?? throw new InvalidOperationException("Rental fixture requires its isolated PostgreSQL configuration.");
        bool Authorized(HttpContext request) => request.Request.Headers["X-Rental-Fixture"] == bootstrap;
        app.MapPost("/fixture/rental-orders", async (HttpContext http) =>
        {
            if (!Authorized(http)) return Results.NotFound();
            var now = DateTimeOffset.UtcNow.ToString("O");
            var order = await store.CreateAsync(Guid.NewGuid(), 1, Subject("customer"),
                new(Draft, "一套活动音响租用（隔离验收）", "隔离原协议 v1", RentalSimulationTerms.Supplement, 30000, 50000),
                new("隔离留存告知 v1", now, null, "隔离测试会员", now, now), http.RequestAborted);
            return Results.Ok(new { order.Key, order.Number });
        });
        app.MapGet("/fixture/rental-orders/{id:guid}", async (Guid id, HttpContext http) =>
            Authorized(http) ? Results.Json(await store.GetParticipantOrderAsync(id, new(Subject("customer"), RentalRole.Customer),
                http.RequestAborted)) : Results.NotFound());
        if(OrderWitness)
            app.MapGet("/fixture/order-witness-token",(HttpContext http,IAntiforgery antiforgery)=>
                Authorized(http)?Results.Ok(new{token=antiforgery.GetAndStoreTokens(http).RequestToken}):Results.NotFound())
                .RequireAuthorization();
        app.MapGet("/fixture/rental-login/{id:guid}/{role}", async (Guid id, string role, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (http.Request.Query["key"] != bootstrap || role is not ("customer" or "merchant" or "reviewer" or "other"))
                return Results.NotFound();
            var properties = new AuthenticationProperties();
            properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = AccessToken(role) }]);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, role), new Claim("sub", role)],
                    CookieAuthenticationDefaults.AuthenticationScheme)), properties);
            var chat = http.Request.Query["view"] == "chat" ? "/chat" : "";
            return Results.LocalRedirect($"/demo/rental-orders/{id:D}{chat}");
        });
    }

    private sealed class RentalDistrictFixture : DelegatingHandler
    {
        public RentalDistrictFixture() : base(new SocketsHttpHandler { UseProxy=false }) { }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var actor = request.Headers.Authorization?.Parameter;
            if(OrderWitness&&request.RequestUri is {} address&&
                (address.AbsolutePath.StartsWith("/api/messages/",StringComparison.Ordinal)
                    ||address.AbsolutePath.StartsWith("/api/hosted-shops/",StringComparison.Ordinal)
                    ||address.AbsolutePath.StartsWith("/api/public/",StringComparison.Ordinal)))
                return base.SendAsync(request,ct);
            object? data = request.RequestUri!.AbsolutePath switch
            {
                "/api/shops/directory" when actor == AccessToken("merchant") =>
                    new[] { new WebShop(1, "隔离音响租用店", "租赁", "隔离小区", true, Role: "Owner") },
                "/api/shops/directory" when OrderWitness && request.RequestUri.Query=="?history=true" =>
                    new[] { new WebShop(1, "隔离验收店铺", "服务", "隔离场地", false) },
                "/api/shops/directory" => Array.Empty<WebShop>(),
                "/api/community-captains/access" => new WebMaintenanceAccess(false, actor == AccessToken("reviewer")),
                "/api/community-captains" when actor == AccessToken("reviewer") => new
                {
                    actor = new { id = Captain, name = "隔离小区团长", admin = false },
                    districts = new[] { new { id = District, name = "隔离小区", active = true, captainId = Captain, version = 1, shops = new[] { 1 } } }
                },
                _ => null
            };
            return Task.FromResult(data is null ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(data) });
        }

    }
}
