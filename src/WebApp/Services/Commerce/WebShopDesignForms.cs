using System.Net;
using eShop.ShopDesign;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Commerce;
public static class WebShopDesignForms
{
    public static void MapShopDesignForms(this WebApplication app){
        app.MapGet("/operations/ai-design/image/{shop:int}/{draft:guid}",async(int shop,Guid draft,HttpContext http,WebWorkspaceContext workspace,WebStoreClient client)=>{
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            var state=await workspace.GetAsync();if(state.OperationShop is not{CanManage:true,Role:"Owner"} own||own.Id!=shop)return Results.StatusCode(StatusCodes.Status403Forbidden);
            try{var image=await client.DesignImageAsync(shop,draft);return Results.Bytes(image.Bytes,image.Mime);}
            catch(WebWorkspaceException e){return Results.StatusCode((int)e.Status);}
        }).RequireAuthorization();
        app.MapPost("/operations/ai-design/{action}",async(string action,HttpContext http,IAntiforgery anti,WebWorkspaceContext workspace,WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>{
            try{
                await anti.ValidateRequestAsync(http);var state=await workspace.GetAsync();
                if(state.OperationShop is not{CanManage:true,Role:"Owner"} shop)return Results.Forbid();
                var scope=new WebStoreScope(context.Account().Subject,shop.Id,shop.Name);var form=await http.Request.ReadFormAsync();
                if(action=="generate"){
                    var kind=form["Kind"].ToString();
                    if(!ShopDesignKinds.Valid(kind))return Results.BadRequest();
                    var intent=forms.Read(form["Token"],scope,$"design-generate-{kind}");
                    if(!int.TryParse(form["ProductId"],out var product))return Results.BadRequest("请选择商品。");
                    if(product!=intent.ProductId)return Results.BadRequest("图片操作对象已变化，请重新打开页面。");
                    await client.QueueDesignAsync(shop.Id,new(intent.ProductKey,kind,product,form["Brief"].ToString(),form["Consent"]=="true"));
                    return Results.LocalRedirect(WebDesignScene.Location(kind,product,true));
                }
                if(form["Confirmed"]!="true")return Results.BadRequest("请核对内容并勾选确认。");
                if(action=="publish"){
                    var intent=forms.Read(form["Token"],scope,"design-publish");
                    var target=await client.PublishDesignAsync(shop.Id,intent.ProductKey,new(intent.OrderId,intent.ProductKey,true));
                    return Results.LocalRedirect(WebDesignScene.Location(target.Kind,target.ProductId,true));
                }else if(action=="restore"){
                    var kind=form["Kind"].ToString();if(!ShopDesignKinds.Valid(kind)||!int.TryParse(form["ProductId"],out var product))return Results.BadRequest();
                    var intent=forms.Read(form["Token"],scope,$"design-restore-{kind}-{product}");
                    await client.RestoreDesignAsync(shop.Id,kind,product,new(intent.OrderId,intent.ProductKey==Guid.Empty?null:intent.ProductKey,true));
                    return Results.LocalRedirect(WebDesignScene.Location(kind,product,true));
                }else return Results.BadRequest();
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新打开当前图片的 AI 弹窗。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return Results.Problem("操作结果尚未确认，请刷新核对；不要重复生成。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024));
    }
}
