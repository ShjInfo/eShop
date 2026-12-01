using System.Security.Claims;
using eShop.Shop.API;
using eShop.ShopDesign;

namespace eShop.PlatformAdmin.API;
internal static class ShopDesignEndpoints
{
    internal static void AddShopDesign(this WebApplicationBuilder builder){
#pragma warning disable EXTEXP0001
        builder.Services.AddHttpClient("ShopDesignImages",c=>c.Timeout=TimeSpan.FromMinutes(3)).ConfigurePrimaryHttpMessageHandler(()=>new SocketsHttpHandler{AllowAutoRedirect=false}).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        builder.Services.AddSingleton<ShopDesignProvider>();builder.Services.AddScoped<ShopDesignService>();builder.Services.AddHostedService<ShopDesignWorker>();
    }
    internal static void MapShopDesign(this WebApplication app){
        var group=app.MapGroup("/api/shops/{id:int}/design").RequireAuthorization("ShopApplicant");
        group.AddEndpointFilter(async(context,next)=>{
            context.HttpContext.Response.Headers.CacheControl="no-store";context.HttpContext.Response.Headers.XContentTypeOptions="nosniff";
            try{
                if(await PlatformMessageAccess.CheckAsync(context.HttpContext) is {} denied)return denied;
                if(!Guid.TryParse(context.HttpContext.User.FindFirstValue("global_person_id"),out var actor))return Results.Forbid();
                var shop=int.Parse(context.HttpContext.Request.RouteValues["id"]!.ToString()!);
                await context.HttpContext.RequestServices.GetRequiredService<ShopDesignService>().Authorize(shop,actor,context.HttpContext.RequestAborted);
                return await next(context);
            }catch(ShopRegistrationException e){return Results.Problem(e.Message,statusCode:e.StatusCode);}
            catch(ShopOperationException e){return Results.Problem(e.Message,statusCode:e.StatusCode);}
            catch(InvalidDataException){return Results.Problem("商品原图无效，请重新上传可读取的静态图片。",statusCode:400);}
            catch(Exception e)when(e is InvalidOperationException or System.Text.Json.JsonException){return Results.Problem("设计服务配置或规则待核对，请联系平台。",statusCode:503);}
        });
        group.MapGet("/config",(ShopDesignService service)=>service.Status());
        group.MapGet("/products",async(int id,string? search,HttpContext c,ShopDesignService service)=>{
            if(search?.Length>80)return Results.BadRequest();
            var catalog=await service.Authorize(id,Actor(c),c.RequestAborted);
            var page=await catalog.GetItemsAsync(0,50,search,true,c.RequestAborted);
            return Results.Ok(page.Data.Select(p=>new ShopDesignProduct(p.Id,p.Name,p.Published)).ToArray());
        });
        group.MapGet("/drafts",(int id,ShopDesignService service,CancellationToken ct)=>service.List(id,ct));
        group.MapPost("/drafts",async(int id,ShopDesignRequest input,HttpContext c,ShopDesignService service)=>Results.Ok(await service.Queue(id,Actor(c),input,c.RequestAborted))).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16*1024));
        group.MapGet("/drafts/{draft:guid}/image",async(int id,Guid draft,ShopDesignService service,CancellationToken ct)=>await service.DraftImage(id,draft,ct) is {} image?Results.Bytes(image.Bytes,image.MimeType):Results.NotFound());
        group.MapPost("/drafts/{draft:guid}/publish",async(int id,Guid draft,ShopDesignPublish input,HttpContext c,ShopDesignService service)=>{
            if(!input.Confirmed)return Results.BadRequest("请先核对并确认使用此图。");
            var row=(await service.List(id,c.RequestAborted)).SingleOrDefault(d=>d.Id==draft&&d.State=="Ready");
            if(row is null||await service.DraftImage(id,draft,c.RequestAborted) is not {} image)return Results.NotFound();
            var snapshot=await service.ValidatePublish(id,row,Actor(c),c.RequestAborted);
            var catalog=await service.Authorize(id,Actor(c),c.RequestAborted);
            return Results.Ok(await catalog.SetDesignAsync(Actor(c),row.Kind,row.ProductId,new(input.Revision,draft,true,snapshot),image,c.RequestAborted));
        });
        group.MapGet("/targets/{kind}/{product:int}",async(int id,string kind,int product,HttpContext c,ShopDesignService service)=>{
            if(!ShopDesignKinds.Valid(kind))return Results.BadRequest();
            var catalog=await service.Authorize(id,Actor(c),c.RequestAborted);return Results.Ok(await catalog.ReadDesignTargetAsync(kind,product,c.RequestAborted));
        });
        group.MapGet("/targets/{kind}/{product:int}/history",async(int id,string kind,int product,HttpContext c,ShopDesignService service)=>{
            if(!ShopDesignKinds.Valid(kind))return Results.BadRequest();
            return Results.Ok(await(await service.Authorize(id,Actor(c),c.RequestAborted)).ReadDesignHistoryAsync(kind,product,c.RequestAborted));
        });
        group.MapPost("/targets/{kind}/{product:int}/restore",async(int id,string kind,int product,ShopDesignPublish input,HttpContext c,ShopDesignService service)=>{
            if(input.ImageId is {} restored){
                var draft=(await service.List(id,c.RequestAborted)).SingleOrDefault(d=>d.Id==restored&&d.Kind==kind&&d.ProductId==product&&d.State=="Ready");
                if(draft is null)return Results.NotFound();input=input with{Snapshot=await service.ValidatePublish(id,draft,Actor(c),c.RequestAborted)};
            }else input=input with{Snapshot=null};
            return Results.Ok(await(await service.Authorize(id,Actor(c),c.RequestAborted)).SetDesignAsync(Actor(c),kind,product,input,null,c.RequestAborted));
        });
        app.MapGet("/api/shops/{id:int}/design-public/{kind}",async(int id,string kind,PlatformAdminRepository platform,HostedShopRuntime runtime,CancellationToken ct)=>{
            if(kind is not("logo" or "leaflet")||!(await platform.ReadPublicShopCardsAsync(id,1,ct)).Items.Any())return Results.NotFound();
            var image=await(await runtime.OpenAsync(id,ct)).ReadActiveDesignImageAsync(kind,0,ct);
            return image is null?Results.NotFound():Results.Bytes(image.Bytes,image.MimeType);
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
    }
    private static Guid Actor(HttpContext context)=>Guid.Parse(context.User.FindFirstValue("global_person_id")!);
}
