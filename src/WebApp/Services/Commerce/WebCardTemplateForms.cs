using System.Globalization;
using eShop.ShopCards;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.Antiforgery;

namespace eShop.WebApp.Services.Commerce;
public static class WebCardTemplateForms
{
    public static void MapCardTemplateForms(this WebApplication app)
    {
        app.MapPost("/operations/card-template/save",async(HttpContext http,IAntiforgery anti,WebWorkspaceContext workspace,WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>{
            try{
                await anti.ValidateRequestAsync(http);
                var state=await workspace.GetAsync();
                if(state.OperationShop is not{CanManage:true,Role:"Owner"} shop)return Results.Forbid();
                var form=await http.Request.ReadFormAsync();
                var intent=forms.Read(form["Token"],new(context.Account().Subject,shop.Id,shop.Name),"card-style");
                await client.SaveCardStyleAsync(shop.Id,new(form["TemplateId"].ToString(),intent.Revision));
                return Results.LocalRedirect("/operations/card-template?saved=true");
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新。");}
            catch(WebWorkspaceException error){return Results.Problem(error.Message,statusCode:(int)error.Status);}
            catch(HttpRequestException){return Results.Problem("保存结果未确认，请刷新核对。",statusCode:503);}
        }).RequireAuthorization();
        app.MapPost("/maintenance/card-theme/save",async(HttpContext http,IAntiforgery anti,WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>{
            try{
                await anti.ValidateRequestAsync(http);var form=await http.Request.ReadFormAsync();
                if(!Guid.TryParse(form["DistrictId"],out var id))return Results.BadRequest();
                var snapshot=await client.CommunityMapRulesAsync();
                var district=snapshot.Districts.SingleOrDefault(d=>d.Id==id&&d.Active&&d.CaptainId==snapshot.Actor.Id);
                if(district is null)return Results.Forbid();
                var intent=forms.Read(form["Token"],new(context.Account().Subject,0,district.Name),"card-theme");
                if(intent.OrderId!=id)return Results.Problem("小区已切换，请刷新。",statusCode:409);
                CommunityCardTheme? theme=null;
                if(form["Action"]=="save"){
                    DateTimeOffset Read(string name){
                        if(!DateTime.TryParseExact(form[name],"yyyy-MM-ddTHH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))throw new ArgumentException("请选择完整的日期时间。");
                        return new(DateTime.SpecifyKind(time,DateTimeKind.Unspecified),TimeSpan.FromHours(8));
                    }
                    theme=new(form["TemplateId"].ToString(),Read("StartsAt"),Read("EndsAt"));
                }else if(form["Action"]!="cancel")return Results.BadRequest();
                await client.SaveCardThemeAsync(id,intent.Revision,theme);
                return Results.LocalRedirect("/maintenance/map-promotion-policy?saved=true");
            }catch(AntiforgeryValidationException){return Results.BadRequest("页面已过期，请刷新。");}
            catch(ArgumentException e){return Results.BadRequest(e.Message);}
            catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(HttpRequestException){return Results.Problem("保存结果未确认，请刷新核对。",statusCode:503);}
        }).RequireAuthorization();
    }
}
