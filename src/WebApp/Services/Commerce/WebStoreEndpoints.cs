using System.Net;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Commerce;

public static class WebStoreEndpoints
{
    public static void MapWebStore(this WebApplication app)
    {
        app.MapCardTemplateForms();
        app.MapShopDesignForms();
        app.MapShopMedia();
        app.MapListingExtras();
        eShop.WebApp.Services.Maintenance.WebListingLibraryEndpoints.MapWebListingLibrary(app);
        app.MapRentalParticipantSimulation();
        eShop.WebApp.Services.Operations.WebOperationEndpoints.MapWebOperations(app);
        eShop.WebApp.Services.Maintenance.WebMaintenanceEndpoints.MapWebMaintenance(app);
        app.MapPost("/maintenance/community-office/save",async(HttpContext http,Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery,
            WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>
        {
            if(!http.Request.HasFormContentType)return Results.BadRequest();
            try{await antiforgery.ValidateRequestAsync(http);}
            catch(Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新加载服务点设置。");}
            try{
                var form=await http.Request.ReadFormAsync(http.RequestAborted);var snapshot=await client.CommunityMapRulesAsync();
                if(!Guid.TryParse(form["DistrictId"],out var id))return Results.BadRequest();
                var district=snapshot.Districts.SingleOrDefault(d=>d.Id==id&&d.Active&&d.CaptainId==snapshot.Actor.Id);
                if(district is null)return Results.Forbid();
                var intent=forms.Read(form["Token"],new(context.Account().Subject,0,district.Name),"community-office");
                if(intent.OrderId!=id)return Results.Problem("小区已变更，请刷新。",statusCode:409);
                double? lat=null,lng=null;
                if(!string.IsNullOrWhiteSpace(form["Latitude"])||!string.IsNullOrWhiteSpace(form["Longitude"])){
                    if(!double.TryParse(form["Latitude"],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var a)||!double.TryParse(form["Longitude"],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var b))return Results.BadRequest("请在地图上选择服务点位置。");
                    lat=a;lng=b;
                }
                await client.SaveCommunityOfficeAsync(id,intent.Revision,new(form["Address"].ToString(),form["Hours"].ToString(),form["Contact"].ToString(),lat,lng));
                return Results.LocalRedirect("/maintenance/map-promotion-policy?saved=true");
            }
            catch(WebWorkspaceException error){return Results.Problem(error.Message,statusCode:(int)error.Status);}
            catch(Exception error)when(error is HttpRequestException or TaskCanceledException){return Results.Problem("服务点保存结果尚未确认，请刷新核对。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024));
        app.MapGet("/maintenance/map-promotion/image/{district:guid}/{shop:int}/{product:int}",async(Guid district,int shop,int product,HttpContext http,WebStoreClient client)=>
        {
            http.Response.Headers.CacheControl="no-store";http.Response.Headers.XContentTypeOptions="nosniff";
            try{var image=await client.CommunityPromotionImageAsync(district,shop,product);return Results.Bytes(image.Bytes,image.Mime);}
            catch(WebWorkspaceException error){return Results.StatusCode((int)error.Status);}
        }).RequireAuthorization();
        app.MapPost("/maintenance/map-promotion/supervise",async(HttpContext http,Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery,
            WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>
        {
            if(!http.Request.HasFormContentType)return Results.BadRequest();
            try{await antiforgery.ValidateRequestAsync(http);}
            catch(Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新加载促销监督页。");}
            try{
                var form=await http.Request.ReadFormAsync(http.RequestAborted);var snapshot=await client.CommunityMapRulesAsync();
                if(!Guid.TryParse(form["DistrictId"],out var id)||!int.TryParse(form["ShopId"],out var shop)||form["Action"] is not {Count:1} action||action[0] is not("hide" or "restore"))return Results.BadRequest();
                var district=snapshot.Districts.SingleOrDefault(d=>d.Id==id&&d.Active&&d.CaptainId==snapshot.Actor.Id&&d.Shops.Contains(shop));
                if(district is null)return Results.Forbid();
                var intent=forms.Read(form["Token"],new(context.Account().Subject,0,district.Name),"map-supervision");
                if(intent.OrderId!=id||intent.ProductId!=shop)return Results.Problem("小区或店铺已变更，请刷新。",statusCode:409);
                await client.SuperviseCommunityPromotionAsync(id,intent.Revision,shop,action[0]=="hide",form["Reason"].ToString());
                return Results.LocalRedirect("/maintenance/map-promotion-policy?saved=true");
            }
            catch(WebWorkspaceException error){return Results.Problem(error.Message,statusCode:(int)error.Status);}
            catch(Exception error)when(error is HttpRequestException or TaskCanceledException){return Results.Problem("监督操作结果尚未确认，请刷新核对。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024));
        app.MapPost("/maintenance/map-promotion-policy/save",async(HttpContext http,Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery,
            WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>
        {
            if(!http.Request.HasFormContentType)return Results.BadRequest();
            try{await antiforgery.ValidateRequestAsync(http);}
            catch(Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新加载小区促销规则。");}
            try{
                var snapshot=await client.CommunityMapRulesAsync();
                var form=await http.Request.ReadFormAsync(http.RequestAborted);
                if(!Guid.TryParse(form["DistrictId"],out var id)||!int.TryParse(form["DisplayDays"],out var display)||!int.TryParse(form["IntervalDays"],out var interval))return Results.BadRequest();
                var district=snapshot.Districts.SingleOrDefault(d=>d.Id==id&&d.Active&&d.CaptainId==snapshot.Actor.Id);
                if(district is null)return Results.Forbid();
                var intent=forms.Read(form["Token"],new(context.Account().Subject,0,district.Name),"map-policy");
                if(intent.OrderId!=id)return Results.Problem("小区已切换，请重新加载。",statusCode:409);
                await client.SaveCommunityMapRuleAsync(id,intent.Revision,display,interval);
                return Results.LocalRedirect("/maintenance/map-promotion-policy?saved=true");
            }
            catch(WebWorkspaceException error){return Results.Problem(error.Message,statusCode:(int)error.Status);}
            catch(Exception error)when(error is HttpRequestException or TaskCanceledException){return Results.Problem("规则保存结果尚未确认，请重新加载核对。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024));
        app.MapPost("/operations/map-promotion/save",async(HttpContext http,Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery,
            WebWorkspaceContext workspace,WebStoreContext context,WebStoreForms forms,WebStoreClient client)=>
        {
            if(!http.Request.HasFormContentType)return Results.BadRequest();
            try{await antiforgery.ValidateRequestAsync(http);}
            catch(Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException){return Results.BadRequest("页面已过期，请重新打开街图促销设置。");}
            try
            {
                var state=await workspace.GetAsync();
                if(state.OperationsError is {} error)return Results.Problem(error,statusCode:503);
                if(state.OperationShop is not {CanManage:true,Role:"Owner"} shop)return Results.Forbid();
                var scope=new WebStoreScope(context.Account().Subject,shop.Id,shop.Name);
                var form=await http.Request.ReadFormAsync(http.RequestAborted);
                var intent=forms.Read(form["Token"],scope,"map-promotion");
                await client.SaveMapPromotionSettingsAsync(shop.Id,WebMapPromotionSettings.FromForm(form,intent.Revision));
                return Results.LocalRedirect("/operations/map-promotion?saved=true");
            }
            catch(ArgumentException error){return Results.Problem(error.Message,statusCode:400);}
            catch(WebWorkspaceException error){return Results.Problem(error.Message,statusCode:(int)error.Status);}
            catch(Exception error)when(error is HttpRequestException or TaskCanceledException){return Results.Problem("保存结果尚未确认，请重新加载街图促销配置后核对。",statusCode:503);}
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024));
        app.MapPost("/operations/location/save", async (HttpContext http, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery,
            WebWorkspaceContext workspace, WebStoreContext context, WebStoreForms forms, WebStoreClient client) =>
        {
            if (!http.Request.HasFormContentType) return Results.BadRequest();
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请重新打开位置设置。"); }
            try
            {
                var state = await workspace.GetAsync();
                if (state.OperationsError is { } error) return Results.Problem(error, statusCode: 503);
                if (state.OperationShop is not { CanManage: true, Role: "Owner" } shop) return Results.Forbid();
                var scope = new WebStoreScope(context.Account().Subject, shop.Id, shop.Name);
                var form = await http.Request.ReadFormAsync(http.RequestAborted);
                var intent = forms.Read(form["Token"], scope, "shop-location");
                if (!Guid.TryParse(form["ApplicationId"], out var application) || application != intent.OrderId ||
                    !double.TryParse(form["Latitude"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lat) ||
                    !double.TryParse(form["Longitude"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lng))
                    return Results.BadRequest("请在地图上选择店铺位置。");
                await client.SaveShopLocationAsync(shop.Id, new(application, form["Location"].ToString(), lat, lng, intent.Revision));
                return Results.LocalRedirect("/operations/location?saved=true");
            }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message, statusCode: (int)error.Status); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("保存结果尚未确认，请重新读取本店位置后核对。", statusCode: 503); }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));
        app.MapPost("/operations/business-hours/save", async (HttpContext http, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery,
            WebWorkspaceContext workspace, WebStoreContext context, WebStoreForms forms, WebStoreClient client) =>
        {
            if (!http.Request.HasFormContentType) return Results.BadRequest();
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException) { return Results.BadRequest("页面已过期，请重新打开作息设置。"); }
            try
            {
                var scope=WebBusinessHours.OperationScope(await workspace.GetAsync(),context.Account().Subject);
                var form=await http.Request.ReadFormAsync(http.RequestAborted);
                var intent=forms.Read(form["Token"],scope,"business-hours");
                await client.SaveBusinessHoursAsync(scope.ShopId,WebBusinessHours.FromForm(form,intent.Revision));
                return Results.LocalRedirect("/operations/business-hours?saved=true");
            }
            catch (ArgumentException error) { return Results.Problem(error.Message,statusCode:400); }
            catch (WebWorkspaceException error) { return Results.Problem(error.Message,statusCode:(int)error.Status); }
            catch (Exception error) when(error is HttpRequestException or TaskCanceledException)
            { return Results.Problem("保存结果尚未确认，请重新读取本店作息后核对。",statusCode:503); }
        }).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024*1024),
            new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { ValueCountLimit = 8192 });
        app.MapGet("/store/{shop:int}/image/{product:int}", async (int shop, int product,
            HttpContext http, WebStoreContext context, WebStoreClient client) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            try
            {
                // A grouped cart can contain products from shops the customer has not entered.
                await context.ForProductAsync(shop);
                var image = await client.ImageAsync(shop, product);
                return Results.Bytes(image.Bytes, image.Mime);
            }
            catch (WebWorkspaceException failure) when (failure.Status is HttpStatusCode.NotFound or HttpStatusCode.BadGateway)
            { return Results.Redirect("/images/store-placeholder.svg"); }
            catch (WebWorkspaceException failure) { return Results.StatusCode((int)failure.Status); }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
            { return Results.Redirect("/images/store-placeholder.svg"); }
        }).RequireAuthorization();
    }
}
