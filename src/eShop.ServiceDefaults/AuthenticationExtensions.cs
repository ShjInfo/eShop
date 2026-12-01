using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace eShop.ServiceDefaults;

public static class AuthenticationExtensions
{
    public static IServiceCollection AddDefaultAuthentication(this IHostApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;

        // {
        //   "Identity": {
        //     "Url": "http://identity",
        //     "Audience": "basket"
        //    }
        // }

        var identitySection = configuration.GetSection("Identity");

        if (!identitySection.Exists())
        {
            // No identity section, so no authentication
            return services;
        }

        // A service validating through the standard introspection endpoint cannot start
        // without its own credential. Failing here is far cheaper than a runtime 401 on
        // every request, which only surfaces as "身份服务暂不可用".
        var useLegacyContext = identitySection.GetValue<bool>("UseLegacyAccountContext");
        if (!useLegacyContext && string.IsNullOrWhiteSpace(identitySection["IntrospectionSecret"]))
            throw new InvalidOperationException(
                "缺少 Identity:IntrospectionSecret。未启用 UseLegacyAccountContext 时，服务必须配置令牌检查凭据。");

        // prevent from mapping "sub" claim to nameidentifier.
        JsonWebTokenHandler.DefaultInboundClaimTypeMap.Remove("sub");

        services.AddHttpClient("IdentityAccountValidation");
        services.AddAuthentication().AddJwtBearer(options =>
        {
            var identityUrl = identitySection.GetRequiredValue("Url");
            var audience = identitySection.GetRequiredValue("Audience");

            options.Authority = identityUrl;
            options.RequireHttpsMetadata = false;
            options.Audience = audience;
            
#if DEBUG
            //Needed if using Android Emulator Locally. See https://learn.microsoft.com/en-us/dotnet/maui/data-cloud/local-web-services?view=net-maui-8.0#android
            options.TokenValidationParameters.ValidIssuers = [identityUrl, "https://10.0.2.2:5243"];
#else
            options.TokenValidationParameters.ValidIssuers = [identityUrl];
#endif
            
            options.TokenValidationParameters.ValidateAudience = false;
            options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    // Every protected request uses current database-backed identity; host and build mode confer no roles.
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.HttpContext.RequestAborted);
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    try
                    {
                        var client=context.HttpContext.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("IdentityAccountValidation");
                        var compatibility=useLegacyContext;
                        using var request=new HttpRequestMessage(compatibility?HttpMethod.Get:HttpMethod.Post,
                            $"{identityUrl.TrimEnd('/')}/{(compatibility?"api/identity/auth/context":"connect/introspect")}");
                        var bearer=AuthenticationHeaderValue.Parse(context.HttpContext.Request.Headers.Authorization.ToString());
                        if(compatibility)request.Headers.Authorization=bearer;
                        else
                        {
                            var secret=identitySection["IntrospectionSecret"];
                            if(string.IsNullOrWhiteSpace(secret))throw new InvalidOperationException("未配置令牌检查服务凭据。");
                            request.Headers.Authorization=new("Basic",Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("account-validation:"+secret)));
                            request.Content=new FormUrlEncodedContent(new Dictionary<string,string>{{"token",bearer.Parameter!},{"token_type_hint","access_token"}});
                        }
                        request.Headers.TryAddWithoutValidation("X-Authorization-Resource",$"{context.HttpContext.Request.Method} {context.HttpContext.Request.Path.ToUriComponent()}");
                        var policies=context.HttpContext.GetEndpoint()?.Metadata.GetOrderedMetadata<Microsoft.AspNetCore.Authorization.IAuthorizeData>();
                        var needed=policies?.Any(policy=>policy.Policy=="PlatformAdmin")==true?"platform-admin"
                            :policies?.Any(policy=>policy.Policy=="ShopApplicant")==true?"shops"
                            :audience is "orders" or "basket" or "webhooks"?audience:null;
                        if(needed is not null)request.Headers.TryAddWithoutValidation("X-Authorization-Permission",needed);
                        using var response=await client.SendAsync(request,deadline.Token);
                        if(!response.IsSuccessStatusCode){context.Fail("账号或会话已失效。");return;}
                        using var data=JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
                        var state=data.RootElement;
                        var subject=context.Principal!.FindFirst("sub")?.Value??context.Principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                        if(!state.GetProperty("active").GetBoolean()||state.GetProperty(compatibility?"subject":"sub").GetString()!=subject)
                        {context.Fail("身份核验结果不匹配。");return;}
                        var claims=context.Principal.Claims.Where(claim=>claim.Type is not ("role" or "global_person_id" or "scope")&&claim.Type!=ClaimTypes.Role).ToList();
                        if(compatibility)
                        {
                            claims.AddRange(state.GetProperty("scopes").EnumerateArray().Select(scope=>new Claim("scope",scope.GetString()!)));
                            claims.AddRange(state.GetProperty("roles").EnumerateArray().Select(role=>new Claim(ClaimTypes.Role,role.GetString()!)));
                            claims.Add(new("global_person_id",state.GetProperty("personGuid").GetGuid().ToString("D")));
                        }
                        else
                        {
                            var scope=state.TryGetProperty("scope",out var scopeValue)?scopeValue.GetString():null;
                            claims.AddRange((scope??"").Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(value=>new Claim("scope",value)));
                            if(state.TryGetProperty("role",out var role))
                                claims.AddRange((role.ValueKind==JsonValueKind.Array?role.EnumerateArray().Select(r=>r.GetString()!):new[]{role.GetString()!}).Select(r=>new Claim(ClaimTypes.Role,r)));
                            // Ownership checks are meaningless without this anchor, so an answer
                            // that omits it is a configuration fault, not a reason to continue.
                            if(!state.TryGetProperty("global_person_id",out var personId)||!Guid.TryParse(personId.GetString(),out var personGuid))
                            {context.Fail("身份核验结果缺少人员标识。");return;}
                            claims.Add(new("global_person_id",personGuid.ToString("D")));
                        }
                        context.Principal=new(new ClaimsIdentity(claims,"Bearer",ClaimTypes.Name,ClaimTypes.Role));
                    }
                    catch(Exception ex) when(ex is HttpRequestException or JsonException or OperationCanceledException or FormatException or KeyNotFoundException or InvalidOperationException)
                    {context.Fail("身份服务暂不可用，无法确认当前会话。");}
                }
            };
        });

        services.AddAuthorization(options=>
        {
            var audience=identitySection.GetRequiredValue("Audience");
            if(audience is "orders" or "basket" or "webhooks")
                options.DefaultPolicy=new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim("scope",audience).Build();
        });

        return services;
    }
}
