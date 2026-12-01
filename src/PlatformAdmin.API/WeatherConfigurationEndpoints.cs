using System.Security.Claims;
using eShop.Weather;

namespace eShop.PlatformAdmin.API;

public static class WeatherConfigurationEndpoints
{
    public static void MapWeatherConfiguration(this WebApplication app)
    {
        var group=app.MapGroup("/api/platform/weather").RequireAuthorization();
        group.AddEndpointFilter(async(context,next)=>
        {
            var http=context.HttpContext;http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            var repo=http.RequestServices.GetRequiredService<PlatformAdminRepository>();
            if(!Guid.TryParse(http.User.FindFirstValue("global_person_id"),out var actor)||!await repo.IsPlatformAdminAsync(actor,http.RequestAborted))return Results.Forbid();
            http.Items["weather-actor"]=actor;
            try{return await next(context);}
            catch(ArgumentException error){return Results.Problem(error.Message,statusCode:400);}
            catch(ShopRegistrationException error){return Results.Problem(error.Message,statusCode:error.StatusCode);}
            catch(InvalidOperationException){return Results.Problem("天气配置或私钥暂不可用，请重新读取配置，必要时重新上传私钥。",statusCode:503);}
            catch(Npgsql.NpgsqlException){return Results.Problem("天气配置暂时无法保存或读取，请稍后重新核对。",statusCode:503);}
        });
        group.MapGet("",(WeatherConfigurationStore store,CancellationToken ct)=>store.Read(ct));
        group.MapPut("",async(WeatherConfigurationInput input,HttpContext http,WeatherConfigurationStore store)=>Results.Ok(await store.Save(input,(Guid)http.Items["weather-actor"]!,http.RequestAborted)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(32768));
        group.MapPost("/test",async(WeatherTestInput input,HttpContext http,WeatherConfigurationStore store,PlatformAdminRepository repo,QWeatherService service)=>
        {
            if(input.Configuration is null)return Results.BadRequest("请填写天气配置。");
            var credentials=await store.Resolve(input.Configuration,true,http.RequestAborted);
            var community=await repo.ReadPublicCommunityAsync(input.CommunityId,http.RequestAborted);
            if(community is null)return Results.BadRequest("请选择已配置中心点的有效平台小区。");
            var weather=await service.Test(credentials,community,http.RequestAborted);
            return Results.Ok(new WeatherConnectionResult(weather.Available,weather.Available?"连接测试通过，已读取所选小区的真实天气。本次测试未保存配置。":weather.Message,community.Name,DateTimeOffset.UtcNow,weather.Available?weather:null));
        }).RequireRateLimiting("weather-configuration-test").WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(32768));
    }
}
