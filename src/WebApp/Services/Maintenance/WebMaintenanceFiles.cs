using System.Text.Json.Nodes;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
namespace eShop.WebApp.Services.Maintenance;
public static class WebMaintenanceFiles
{
    public static void MapMaintenanceFiles(this WebApplication app){
        app.MapGet("/maintenance/files/{kind}",async(string kind,HttpContext http,WebMaintenanceService service,WebStoreClient client)=>{
            http.Response.Headers.CacheControl="private, no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            try{
                if(kind=="agreement"){
                    await service.Scope("agreement");var file=await client.MaintenanceFileAsync("api/shop-agreement?download=true");return (IResult)Results.File(file.Bytes,file.Mime,"平台开店协议"+(file.Mime.StartsWith("application/pdf",StringComparison.Ordinal)?".pdf":".txt"));
                }
                JsonNode? document;string name;
                if(kind is "logo" or "license" or "storefront"&&Guid.TryParse(http.Request.Query["application"],out var application)){
                    await service.Scope("applications");document=await client.MaintenanceAsync($"api/shop-applications/{application}/images/{kind}");name=document?["fileName"]?.ToString()??"申请附件";
                    return Results.File(Convert.FromBase64String(document?["content"]?.ToString()??throw new KeyNotFoundException()),"application/octet-stream",Path.GetFileName(name));
                }
                if(kind is "signature" or "signed" or "source"&&Guid.TryParse(http.Request.Query["application"],out var signedApplication)){
                    await service.Scope("applications");document=await client.MaintenanceAsync($"api/shop-applications/{signedApplication}/agreement-archive/{kind}");name=document?["fileName"]?.ToString()??"签署资料";
                    return Results.File(Convert.FromBase64String(document?["content"]?.ToString()??throw new KeyNotFoundException()),"application/octet-stream",Path.GetFileName(name));
                }
                if(kind=="evidence"&&Guid.TryParse(http.Request.Query["district"],out var district)&&Guid.TryParse(http.Request.Query["file"],out var evidence)){
                    await service.Scope("community-work");document=await client.MaintenanceAsync($"api/community-captains/districts/{district}/files/{evidence}");name=document?["info"]?["name"]?.ToString()??"事务证据";
                    return Results.File(Convert.FromBase64String(document?["data"]?.ToString()??throw new KeyNotFoundException()),"application/octet-stream",Path.GetFileName(name));
                }
                return Results.NotFound();
            }catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}catch(KeyNotFoundException){return Results.NotFound();}
        }).RequireAuthorization();
    }
}
