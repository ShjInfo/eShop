using System.Text.Json;
using eShop.WebApp.Components.Workspace;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;

namespace eShop.WebApp.Services.Operations;
public static class WebOperationEndpoints
{
    public static void MapWebOperations(this WebApplication app){
        app.MapOperationFiles();
        app.MapInventoryVerification();
        app.MapPosWorkspace();
        app.MapShopVoucherEvidence();
        app.MapGet("/operations/print/{module}", async(string module,HttpContext http,WebOperationService service,eShop.WebApp.Services.Commerce.WebStoreClient client,eShop.WebApp.Services.Commerce.WebStoreForms forms)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                if(!WebInventoryPrinting.Supports(module))return (IResult)Results.NotFound();
                var query=http.Request.Query;
                if(!long.TryParse(query["id"],out var id)||id<=0)return Results.BadRequest("请先选择本店单据。");
                var page=await service.Read(module,query["view"],id.ToString(System.Globalization.CultureInfo.InvariantCulture),query);
                var document=await WebInventoryPrinting.Read(page,client);
                if(document.Id!=id)return Results.BadRequest("单据标识不一致。");
                var width=query["width"].ToString()=="80"?80:58;
                var copies=int.TryParse(query["copies"],out var count)&&count is >=1 and <=20?count:1;
                var mode=query["mode"].ToString()=="label"?"label":"document";
                if(mode=="label"&&document.Labels.Count==0)return Results.BadRequest("本单没有可打印的商品标签。");
                if(query["label"].Count>0&&!document.Labels.Any(x=>x.Key==query["label"].ToString()))return Results.BadRequest("标签行不存在或已变化。");
                return new RazorComponentResult<InventoryPrintPage>(new{Document=document,Module=module,VerifyToken=forms.Protect(page.Scope.Store,WebInventoryVerification.Purpose(module,page.View.Key),revision:id),ReturnUrl=WebOperationCatalog.Url(module,page.View.Key,page.Id),ViewKey=page.View.Key,Mode=mode,LabelKey=query["label"].ToString(),PaperWidth=width,Copies=copies});
            }catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is FormatException or ArgumentException or JsonException){return Results.Problem("单据打印资料不完整，请返回重新查询。",statusCode:400);}
            catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return Results.Problem("暂时无法读取本店单据，请稍后重试。",statusCode:503);}
        }).RequireAuthorization();
        app.MapPost("/operations/guidance",async(HttpContext http,IAntiforgery anti,WebOperationService service,eShop.WebApp.Services.Commerce.WebStoreForms forms,eShop.WebApp.Services.Commerce.WebStoreClient client)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                await anti.ValidateRequestAsync(http);var posted=await http.Request.ReadFormAsync();var scene=posted["Scene"].ToString();if(scene is not("review" or "bridge" or "voucher-correction" or "voucher-entry"))return Results.BadRequest();
                var scope=await service.Scope();if(scope.Role is not("Owner" or "Accountant")||scene is ("review" or "bridge")&&scope.Role!="Owner")return Results.Forbid();
                var intent=forms.Read(posted["Token"],scope.Store,"business-guidance-"+scene);var question=posted["Question"].ToString().Trim();if(question.Length is <1 or >500)return Results.BadRequest("请输入500字以内的问题。");
                DateOnly? postingDate=null;
                if(scene=="voucher-entry"){
                    if(!DateOnly.TryParseExact(posted["PostingDate"].ToString(),"yyyy-MM-dd",out var day)||day==default)return Results.BadRequest("请先选择凭证日期。");
                    postingDate=day;
                }
                var result=await client.OperationAsync(scope.Store.ShopId,$"@api/shop-ai/{scope.Store.ShopId}/opening",HttpMethod.Post,JsonSerializer.SerializeToNode(new{RequestId=intent.ProductKey,Field=scene=="bridge"?"review":scene,Question=question,PostingDate=postingDate,VoucherKey=scene=="voucher-correction"?(Guid?)intent.OrderId:null},WebOperationFields.Json));
                return Results.Ok(new{Answer=result,Token=forms.Protect(scope.Store,"business-guidance-"+scene,productKey:Guid.NewGuid(),order:intent.OrderId)});
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新业务页。");}catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return Results.Problem("指导结果尚未确认，可使用原问题重试；已开始的分析可能完成并计量。",statusCode:503);}
        }).RequireAuthorization();
        app.MapPost("/operations/work/{module}/review",async(string module,HttpContext http,IAntiforgery anti,WebOperationService service)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                await anti.ValidateRequestAsync(http);var form=await http.Request.ReadFormAsync();string token;
                try{token=await service.Review(form["Token"].ToString(),module,form);}
                catch(Exception e)when(e is FormatException or JsonException or WebWorkspaceException){
                    var (editing,live,action)=await service.Validate(form["Token"].ToString(),module,"edit");
                    var schema=WebOperationService.Schema(action,live);var values=WebOperationFields.Restore(schema,System.Text.Json.Nodes.JsonNode.Parse(editing.Body)!.AsObject(),form);
                    return (IResult)new RazorComponentResult<OperationEditDocument>(new{Module=module,Token=form["Token"].ToString(),ShopName=live.Store.ShopName,Action=action,Schema=schema,Values=values,Error=e.Message}){StatusCode=e is WebWorkspaceException error?(int)error.Status:400};
                }
                var intent=service.Inspect(token);var scope=await service.Scope(WebOperationCatalog.Module(module).TenantStateRequired);
                return (IResult)new RazorComponentResult<OperationReviewDocument>(new{Intent=intent,Token=token,ShopName=scope.Store.ShopName});
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新打开表单。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(Exception e)when(e is FormatException or JsonException){return Results.Problem(e.Message,statusCode:400);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024*1024),new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute{ValueLengthLimit=12*1024*1024});
        app.MapPost("/operations/work/{module}/execute",async(string module,HttpContext http,IAntiforgery anti,WebOperationService service)=>{
            http.Response.Headers.CacheControl="no-store";
            try{
                await anti.ValidateRequestAsync(http);var form=await http.Request.ReadFormAsync();if(form["Confirmed"]!="true")return Results.BadRequest("请先核对并确认本次操作。");
                var token=form["Token"].ToString();var (intent,scope,_)=await service.Validate(token,module,"review");
                try{var result=await service.Execute(token,module);return (IResult)new RazorComponentResult<OperationReviewDocument>(new{Intent=intent,Token=token,ShopName=scope.Store.ShopName,Executed=true,Result=result});}
                catch(WebWorkspaceException e){return new RazorComponentResult<OperationReviewDocument>(new{Intent=intent,Token=token,ShopName=scope.Store.ShopName,Error=e.Message}){StatusCode=(int)e.Status};}
                catch(Exception e)when(e is HttpRequestException or TaskCanceledException){return new RazorComponentResult<OperationReviewDocument>(new{Intent=intent,Token=token,ShopName=scope.Store.ShopName,Error="尚未确认提交结果，请先返回查询最新记录；如需重试，应使用本次原请求，避免重复办理。"}){StatusCode=503};}
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新打开表单。");}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(24*1024*1024),new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute{ValueLengthLimit=24*1024*1024});
    }
}
