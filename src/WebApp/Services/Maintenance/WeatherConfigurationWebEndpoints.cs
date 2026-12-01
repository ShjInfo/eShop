using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using eShop.Weather;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Operations;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Maintenance;

public static class WeatherConfigurationWebEndpoints
{
    public static void MapWeatherConfigurationEditor(this WebApplication app)
    {
        app.MapPost("/maintenance/weather/{command}",async(string command,HttpContext http,IAntiforgery anti,WebMaintenanceService maintenance,WebStoreClient client)=>
        {
            http.Response.Headers.CacheControl="no-store";
            if(command is not("save" or "test"))return Results.NotFound();
            try
            {
                if(http.Request.ContentLength is >49152)return Results.BadRequest("配置内容过大，私钥文件须在16KB以内。");
                var size=http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                if(size is {IsReadOnly:false})size.MaxRequestBodySize=49152;
                await anti.ValidateRequestAsync(http);await maintenance.Scope("weather-settings");
                var form=await http.Request.ReadFormAsync(http.RequestAborted);string Value(string key)=>form[key].ToString();
                if(!long.TryParse(Value("Revision"),out var revision)||revision<0)return Results.BadRequest("页面版本无效，请重新读取配置。");
                if(form.Files.Count>1)return Results.BadRequest("请只选择一个Ed25519私钥PEM文件。");
                string? pem=null;var file=form.Files.GetFile("PrivateKeyFile");
                if(form.Files.Count>0&&file is null)return Results.BadRequest("私钥文件字段无效。");
                if(file is not null&&file.Length>0)
                {
                    if(file.Length>16384)return Results.BadRequest("私钥文件不能超过16KB。");
                    using var reader=new StreamReader(file.OpenReadStream(),new UTF8Encoding(false,true));pem=await reader.ReadToEndAsync(http.RequestAborted);
                    if(pem.Length>16384)return Results.BadRequest("私钥文件不能超过16KB。");
                }
                var input=new WeatherConfigurationInput(revision,Value("Enabled")=="true",Value("ApiHost"),Value("DeveloperId"),Value("ProjectId"),Value("CredentialId"),pem);
                JsonNode? result;
                if(command=="test")
                {
                    if(!Guid.TryParse(Value("CommunityId"),out var communityId))return Results.BadRequest("请选择用于测试的平台小区。");
                    result=await client.MaintenanceAsync("api/platform/weather/test",HttpMethod.Post,JsonSerializer.SerializeToNode(new WeatherTestInput(input,communityId),WebOperationFields.Json));
                }
                else result=await client.MaintenanceAsync("api/platform/weather",HttpMethod.Put,JsonSerializer.SerializeToNode(input,WebOperationFields.Json));
                return Results.Json(result);
            }
            catch(AntiforgeryValidationException){return Results.Problem("页面已过期，请重新读取配置。",statusCode:400);}
            catch(WebWorkspaceException error){return Results.Problem(error.Message,statusCode:(int)error.Status);}
            catch(DecoderFallbackException){return Results.Problem("私钥文件须为UTF-8文本格式的PEM文件。",statusCode:400);}
            catch(InvalidDataException){return Results.Problem("配置或文件格式无效，请核对文件大小后重试。",statusCode:400);}
            catch(Exception error)when(error is HttpRequestException or TaskCanceledException or JsonException){return Results.Problem("天气服务暂不可用；若正在保存，请重新读取配置核对结果。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(49152));
    }
}
