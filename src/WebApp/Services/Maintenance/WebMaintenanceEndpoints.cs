using System.Text.Json;
using System.Text.Json.Nodes;
using eShop.WebApp.Components.Workspace;
using eShop.WebApp.Services.Operations;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
namespace eShop.WebApp.Services.Maintenance;
public static class WebMaintenanceEndpoints
{
    public static void MapWebMaintenance(this WebApplication app){
        app.MapPlatformFeeWeb();
        app.MapMaintenanceFiles();
        app.MapFestivalEditor();
        app.MapWeatherConfigurationEditor();
        app.MapGet("/maintenance/districts/{id:guid}/center-suggestion",async(Guid id,HttpContext http,WebMaintenanceService service,eShop.WebApp.Services.Commerce.WebStoreClient client)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                await service.Scope("districts");
                return Results.Json(await client.MaintenanceAsync($"api/community-captains/districts/{id}/center-suggestion"));
            }catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return Results.Problem("建议位置暂不可用，请稍后重试。",statusCode:503);}
        }).RequireAuthorization();
        app.MapPost("/maintenance/work/{module}/review",async(string module,HttpContext http,IAntiforgery anti,WebMaintenanceService service)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                await anti.ValidateRequestAsync(http);var form=await http.Request.ReadFormAsync();string token;
                try{token=await service.Review(form["Token"].ToString(),module,form);}
                catch(Exception e)when(e is FormatException or JsonException){
                    var (editing,_,action)=await service.Validate(form["Token"].ToString(),module,"edit");var schema=WebMaintenanceService.Schema(action);
                    return (IResult)new RazorComponentResult<OperationEditDocument>(new{Module=module,PostUrl=$"/maintenance/work/{module}/review",BackUrl=WebMaintenanceCatalog.Url(module,editing.View,editing.Id),Token=form["Token"].ToString(),Action=action,Schema=schema,Values=WebOperationFields.Restore(schema,JsonNode.Parse(editing.Body)!.AsObject(),form),Error=e.Message,ShopName="维护操作"}){StatusCode=400};
                }
                return (IResult)new RazorComponentResult<MaintenanceReviewDocument>(new{Module=module,Intent=service.Inspect(token),Token=token});
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新打开维护表单。");}catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024*1024),new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute{ValueLengthLimit=12*1024*1024});
        app.MapPost("/maintenance/work/{module}/execute",async(string module,HttpContext http,IAntiforgery anti,WebMaintenanceService service)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                await anti.ValidateRequestAsync(http);var form=await http.Request.ReadFormAsync();if(form["Confirmed"]!="true")return Results.BadRequest("请核对并明确确认本次维护操作。");
                var token=form["Token"].ToString();var (intent,_,_)=await service.Validate(token,module,"review");
                try{var result=await service.Execute(token,module);return (IResult)new RazorComponentResult<MaintenanceReviewDocument>(new{Module=module,Intent=intent,Token=token,Executed=true,Result=result});}
                catch(WebWorkspaceException e){return new RazorComponentResult<MaintenanceReviewDocument>(new{Module=module,Intent=intent,Token=token,Error=e.Message}){StatusCode=(int)e.Status};}
                catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return new RazorComponentResult<MaintenanceReviewDocument>(new{Module=module,Intent=intent,Token=token,Error="结果尚未确认，请先查询最新记录，保留原请求，不另建同一操作重复提交。"}){StatusCode=503};}
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新打开维护记录。");}catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024*1024),new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute{ValueLengthLimit=12*1024*1024});
    }
}
