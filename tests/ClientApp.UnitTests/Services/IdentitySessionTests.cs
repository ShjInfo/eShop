using System.Net;
using System.Text;
using System.Text.Json;
using ClientApp.UnitTests.Mocks;
using eShop.ClientApp.Models.Token;
using eShop.ClientApp.Services.Identity;

namespace ClientApp.UnitTests.Services;

[TestClass]
public class IdentitySessionTests
{
    [TestMethod]
    public async Task PasswordLoginUsesProjectEndpointAndRetainsPersistentSessionCredential()
    {
        var settings=await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        using var handler=new SessionHandler(async request=>
        {
            if(request.RequestUri!.AbsolutePath=="/api/identity/auth/login")
            {
                using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None));
                Assert.AreEqual("existing-user",body.RootElement.GetProperty("UserName").GetString());
                return Json(JsonSerializer.Serialize(new{access_token="signed-in",refresh_token="eshop.rt.login",expires_in=900,expires_at=DateTimeOffset.UtcNow.AddMinutes(15)}));
            }
            Assert.AreEqual("/api/identity/account/session",request.RequestUri.AbsolutePath);
            Assert.AreEqual("signed-in",request.Headers.Authorization?.Parameter);
            return Session("synchronized",DateTimeOffset.UtcNow.AddMinutes(15));
        });
        Assert.IsTrue(await Create(settings,handler).SignInAsync("existing-user","same-password"));
        Assert.AreEqual("eshop.rt.login",(await settings.GetUserTokenAsync())?.RefreshToken);
    }

    [TestMethod]
    public async Task PersistentRefreshUsesProjectEndpointAndStoresRotatedSecret()
    {
        var settings=await SettingsAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await settings.SetUserTokenAsync(new UserToken{AccessToken="expired",RefreshToken="eshop.rt.original",ExpiresAt=DateTimeOffset.UtcNow.AddMinutes(-1)});
        using var handler=new SessionHandler(async request=>
        {
            if(request.RequestUri!.AbsolutePath=="/api/identity/auth/refresh")
            {
                using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None));
                Assert.AreEqual("eshop.rt.original",body.RootElement.GetProperty("RefreshToken").GetString());
                return Json(JsonSerializer.Serialize(new{access_token="renewed",refresh_token="eshop.rt.rotated",expires_at=DateTimeOffset.UtcNow.AddMinutes(15)}));
            }
            Assert.AreEqual("renewed",request.Headers.Authorization?.Parameter);
            return Session("current",DateTimeOffset.UtcNow.AddMinutes(15));
        });
        await Create(settings,handler).RefreshSessionAsync();
        Assert.AreEqual("eshop.rt.rotated",(await settings.GetUserTokenAsync())?.RefreshToken);
    }

    [TestMethod]
    public async Task ValidLegacySessionAdoptsMigratedCredentialWithoutChangingAccount()
    {
        var settings=await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        using var handler=new SessionHandler(_=>Task.FromResult(Json(JsonSerializer.Serialize(new
        {
            access_token="migrated",refresh_token="eshop.rt.migrated",expires_at=DateTimeOffset.UtcNow.AddMinutes(15),is_guest=false,registered_for_machine=true,
            customer=new{sub="existing-subject",roles=new[]{"Registered"},isGuest=false}
        }))));
        var service=Create(settings,handler);await service.RefreshSessionAsync();
        Assert.AreEqual("eshop.rt.migrated",(await settings.GetUserTokenAsync())?.RefreshToken);
        Assert.IsFalse((await service.GetUserInfoAsync()).IsGuest);
    }

    [TestMethod]
    public async Task StartupReplacesTokenAndUsesExactServerExpiry()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddMinutes(30));
        var expiry = DateTimeOffset.UtcNow.AddHours(2).AddTicks(-123);
        using var handler = new SessionHandler(_ => Task.FromResult(Session("new-session", expiry)));
        var service = Create(settings, handler);
        await service.RefreshSessionAsync();
        var stored = await settings.GetUserTokenAsync();
        Assert.AreEqual("new-session", stored?.AccessToken);
        Assert.AreEqual(expiry, stored?.ExpiresAt);
        Assert.AreEqual("refresh-original", stored?.RefreshToken);
        Assert.AreEqual("id-original", stored?.IdToken);
        Assert.IsFalse((await service.GetUserInfoAsync()).IsGuest);
        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public async Task ExpiredTokenUsesRefreshGrantBeforeSynchronizingAndKeepsRotatedCredential()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        using var handler = new SessionHandler(async request =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
            {
                var form = await request.Content!.ReadAsStringAsync(CancellationToken.None);
                Assert.IsTrue(form.Contains("grant_type=refresh_token", StringComparison.Ordinal));
                Assert.IsTrue(form.Contains("refresh_token=refresh-original", StringComparison.Ordinal));
                return Json("""{"access_token":"refreshed","refresh_token":"rotated","token_type":"Bearer","expires_in":7200}""");
            }
            Assert.AreEqual("refreshed", request.Headers.Authorization?.Parameter);
            return Session("synchronized", DateTimeOffset.UtcNow.AddHours(2));
        });
        await Create(settings, handler).RefreshSessionAsync();
        var stored = await settings.GetUserTokenAsync();
        Assert.AreEqual("synchronized", stored?.AccessToken);
        Assert.AreEqual("rotated", stored?.RefreshToken);
        Assert.AreEqual(2, handler.Calls);
    }

    [TestMethod]
    public async Task FailedServerLogoutStillInvalidatesTheLocalCustomer()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        var context = new CustomerContext(settings);
        using var handler = new SessionHandler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/logout", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : Session("signed-in", DateTimeOffset.UtcNow.AddHours(2))));
        var service = Create(settings, handler, context);

        await service.RefreshSessionAsync();
        var session = context.Current.Scope;
        Assert.IsTrue(session.IsAuthenticated);
        Assert.IsTrue(context.TrySetBasketCount(session, null, 3));

        Assert.IsFalse(await service.SignOutAsync());
        Assert.IsFalse(context.Current.Scope.IsAuthenticated);
        Assert.AreEqual(0, context.GetBasketCount(null));
        Assert.IsFalse(context.TrySetBasketCount(session, null, 5));
    }

    [TestMethod]
    public async Task NearExpirySessionRenewsWithoutUsingAnExpiredBearer()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddMinutes(3));
        var expiry = DateTimeOffset.UtcNow.AddHours(2);
        using var handler = new SessionHandler(request =>
        {
            Assert.AreEqual("/api/identity/account/session", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Session("renewed", expiry));
        });
        Assert.AreEqual("renewed", await Create(settings, handler).GetAuthTokenAsync());
        Assert.AreEqual(expiry, (await settings.GetUserTokenAsync())?.ExpiresAt);
    }

    [TestMethod]
    public async Task ConcurrentRequestsShareOneStartupSynchronization()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        using var handler = new SessionHandler(_ => Task.FromResult(Session("shared", DateTimeOffset.UtcNow.AddHours(2))));
        var service = Create(settings, handler);
        var tokens = await Task.WhenAll(service.GetAuthTokenAsync(), service.GetAuthTokenAsync());
        CollectionAssert.AreEqual(new[] { "shared", "shared" }, tokens);
        Assert.AreEqual(1, handler.Calls);
    }

    [TestMethod]
    public async Task ServerRejectingCachedTokenTriggersRefreshGrant()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        using var handler = new SessionHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
                return Task.FromResult(Json("""{"access_token":"refreshed","token_type":"Bearer","expires_in":7200}"""));
            return Task.FromResult(request.Headers.Authorization?.Parameter == "old"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Session("accepted", DateTimeOffset.UtcNow.AddHours(2)));
        });
        Assert.AreEqual("accepted", await Create(settings, handler).GetAuthTokenAsync());
        Assert.AreEqual(3, handler.Calls);
        Assert.AreEqual("refresh-original", (await settings.GetUserTokenAsync())?.RefreshToken);
    }

    [TestMethod]
    public async Task InvalidRefreshCredentialStartsGuestWithoutReusingAccountIdentity()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        using var handler = new SessionHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token")
                return Task.FromResult(Json("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest));
            Assert.IsNull(request.Headers.Authorization);
            return Task.FromResult(Session("guest", DateTimeOffset.UtcNow.AddHours(2), guest: true));
        });
        var service = Create(settings, handler);
        await service.RefreshSessionAsync();
        Assert.AreEqual("guest", (await settings.GetUserTokenAsync())?.RefreshToken);
        Assert.IsTrue((await service.GetUserInfoAsync()).IsGuest);
        Assert.IsTrue(service.RequiresSignIn);
    }

    [TestMethod]
    public async Task ReopenedSessionRestoresStoredTokenAndShopRoleAfterTemporaryFailure()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        var stored = await settings.GetUserTokenAsync();
        var attempts = 0;
        using var handler = new SessionHandler(request =>
        {
            Assert.AreEqual(stored.AccessToken, request.Headers.Authorization?.Parameter);
            if (++attempts == 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            return Task.FromResult(Json(JsonSerializer.Serialize(new
            {
                access_token = "restored", expires_at = DateTimeOffset.UtcNow.AddHours(1),
                is_guest = false, registered_for_machine = true,
                customer = new { sub = "existing-subject", roles = new[] { "Registered", "ShopAdministrator" } }
            })));
        });
        var reopened = Create(settings, handler);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(reopened.RefreshSessionAsync);
        Assert.AreEqual(stored.RefreshToken, (await settings.GetUserTokenAsync()).RefreshToken);
        Assert.IsFalse(reopened.RequiresSignIn);

        await reopened.RefreshSessionAsync();
        var user = await reopened.GetUserInfoAsync();
        Assert.AreEqual("existing-subject", user.UserId);
        Assert.AreEqual(eShop.ClientApp.Services.Navigation.ManagementTab.Operations,
            eShop.ClientApp.Services.Navigation.ManagementNavigationPolicy.GetTab(user.Roles));
        Assert.AreEqual(2, attempts);
    }

    [TestMethod]
    public async Task TemporaryRefreshFailureKeepsAccountCredentialsForRetry()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        using var handler = new SessionHandler(_ => Task.FromResult(Json("""{"error":"temporarily_unavailable"}""", HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => Create(settings, handler).RefreshSessionAsync());
        Assert.AreEqual("old", (await settings.GetUserTokenAsync())?.AccessToken);
        Assert.AreEqual("refresh-original", (await settings.GetUserTokenAsync())?.RefreshToken);
    }

    [TestMethod]
    public async Task TemporaryServerFailureDoesNotEraseRefreshCredentials()
    {
        var settings = await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        using var handler = new SessionHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        Assert.AreEqual("", await Create(settings, handler).GetAuthTokenAsync());
        Assert.AreEqual("old", (await settings.GetUserTokenAsync())?.AccessToken);
        Assert.AreEqual("refresh-original", (await settings.GetUserTokenAsync())?.RefreshToken);
    }

    [TestMethod]
    public async Task PasswordRecoveryUsesAnonymousEndpointAndDoesNotAutomaticallySignIn()
    {
        var settings=await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        using var handler=new SessionHandler(async request=>
        {
            Assert.AreEqual("/api/identity/auth/password-reset",request.RequestUri!.AbsolutePath);
            Assert.IsNull(request.Headers.Authorization);
            using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None));
            Assert.AreEqual("one-time-code",json.RootElement.GetProperty("ResetCode").GetString());
            return Json("{\"message\":\"密码已设置，请重新登录。\"}");
        });
        var result=await Create(settings,handler).CompletePasswordResetAsync(new("customer","one-time-code","NewCustomer123$","NewCustomer123$"));
        Assert.Contains("重新登录",result);
        Assert.AreEqual("old",(await settings.GetUserTokenAsync())?.AccessToken);
        Assert.AreEqual(1,handler.Calls);
    }

    [TestMethod]
    [DataRow("email","customer@example.test")]
    [DataRow("sms","+8613800138000")]
    public async Task SelfServiceRecoverySendsToContactEndpointsWithoutAnAccountToken(string channel,string destination)
    {
        var settings=await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        var challenge=Guid.NewGuid();var calls=0;
        using var handler=new SessionHandler(async request=>
        {
            calls++;Assert.IsNull(request.Headers.Authorization);
            using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None));
            if(request.RequestUri!.AbsolutePath.EndsWith("recovery/send",StringComparison.Ordinal))
            {
                Assert.AreEqual(channel,json.RootElement.GetProperty("Channel").GetString());
                Assert.AreEqual(destination,json.RootElement.GetProperty("Destination").GetString());
                return Json(JsonSerializer.Serialize(new{challengeId=challenge,message="如果账号符合条件，将发送验证码。",expiresIn=600}));
            }
            Assert.AreEqual("/api/identity/contact/recovery/complete",request.RequestUri.AbsolutePath);
            Assert.AreEqual(challenge,json.RootElement.GetProperty("ChallengeId").GetGuid());
            return Json("{\"message\":\"密码已设置，请重新登录。\"}");
        });
        var identity=Create(settings,handler);
        var result=await identity.RequestContactCodeAsync(new(channel,destination),true);
        Assert.AreEqual(challenge,result.ChallengeId);
        Assert.Contains("重新登录",await identity.CompleteContactRecoveryAsync(new(challenge,"12345678","ContactNew123$","ContactNew123$")));
        Assert.AreEqual(2,calls);Assert.AreEqual("old",(await settings.GetUserTokenAsync())?.AccessToken);
    }

    [TestMethod]
    public async Task RegistrationVerificationDoesNotAttachExistingCredentialsOrRetryAnUncertainSend()
    {
        var settings=await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        using var handler=new SessionHandler(request=>
        {
            Assert.IsNull(request.Headers.Authorization);
            Assert.AreEqual("/api/identity/contact/registration/send",request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json("{\"detail\":\"验证码发送服务尚未配置。\"}",HttpStatusCode.ServiceUnavailable));
        });
        var error=await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>Create(settings,handler).RequestContactCodeAsync(new("email","customer@example.test"),false));
        Assert.Contains("尚未配置",error.Message);Assert.AreEqual(1,handler.Calls);
    }

    [TestMethod]
    public async Task DeviceSessionRejectionClearsRevokedIdentityAndCustomerCounts()
    {
        var settings=await SettingsAsync(DateTimeOffset.UtcNow.AddHours(1));
        var context=new CustomerContext(settings);
        var revoked=false;
        using var handler=new SessionHandler(request=>
        {
            var path=request.RequestUri!.AbsolutePath;
            if(path=="/api/identity/sessions")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            if(path=="/connect/token")
                return Task.FromResult(Json("""{"error":"invalid_grant"}""",HttpStatusCode.BadRequest));
            Assert.AreEqual("/api/identity/account/session",path);
            if(!revoked)return Task.FromResult(Session("registered-token",DateTimeOffset.UtcNow.AddHours(1)));
            return Task.FromResult(request.Headers.Authorization is not null
                ?new HttpResponseMessage(HttpStatusCode.Unauthorized)
                :Session("guest-token",DateTimeOffset.UtcNow.AddHours(1),guest:true));
        });
        var identity=Create(settings,handler,context);
        await identity.RefreshSessionAsync();
        var previous=context.Current.Scope;
        Assert.IsTrue(previous.IsAuthenticated);
        Assert.IsTrue(context.TrySetBasketCount(previous,null,7));
        Assert.IsTrue(context.TrySetUnreadCount(previous,4));
        revoked=true;
        using var client=new HttpClient(handler);
        var devices=new AccountDevicesService(client,settings,identity);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(()=>devices.ListAsync(CancellationToken.None));
        Assert.IsFalse(context.Current.Scope.IsAuthenticated);
        Assert.AreEqual(0,context.GetBasketCount(null));
        Assert.AreEqual(0,context.Current.UnreadCount);
        Assert.IsFalse(context.TrySetBasketCount(previous,null,9));
        Assert.IsTrue(identity.RequiresSignIn);
        Assert.AreEqual("guest",(await settings.GetUserTokenAsync())!.RefreshToken);
    }

    private static IdentityService Create(MockSettingsService settings, HttpMessageHandler handler, CustomerContext? context = null)
        => new(null!, settings, handler, null!, context);
    private static async Task<MockSettingsService> SettingsAsync(DateTimeOffset expires)
    {
        var settings = new MockSettingsService { IdentityEndpointBase = "https://identity.test", ClientId = "maui", ClientSecret = "test" };
        await settings.SetUserTokenAsync(new UserToken { AccessToken = "old", RefreshToken = "refresh-original", IdToken = "id-original", ExpiresAt = expires });
        return settings;
    }
    private static HttpResponseMessage Session(string token, DateTimeOffset expiry, bool guest = false)
        => Json(JsonSerializer.Serialize(new
        {
            access_token = token, expires_in = 7200, expires_at = expiry, is_guest = guest, registered_for_machine = true,
            customer = new { sub = guest ? "guest" : "registered", isGuest = guest, roles = new[] { guest ? "Guests" : "Registered" } }
        }));
    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    private sealed class SessionHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Calls++; return respond(request); }
    }
}
