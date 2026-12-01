namespace eShop.PlatformAdmin.API;
public static class LocalShopDiscoveryEndpoints
{
    public static void MapLocalShopDiscovery(this WebApplication app)
    {
        app.MapGet("/api/shops/{id:int}/local-discovery/image/{product:int}/{key:guid}",async(int id,int product,Guid key,HttpContext c,HostedShopRuntime runtime,CancellationToken ct)=>{
            c.Response.Headers.CacheControl="no-store";c.Response.Headers.XContentTypeOptions="nosniff";
            try{var image=await(await runtime.OpenAsync(id,ct)).GetGalleryImageAsync(product,key,ct,false);
                return image is not null&&image.MimeType is "image/png" or "image/jpeg" or "image/webp"?Results.File(image.Path,image.MimeType):Results.NotFound();
            }catch(ShopRegistrationException error){return Results.Problem(error.Message,statusCode:error.StatusCode);}
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
        app.MapGet("/api/shops/{id:int}/local-discovery",async(int id,HttpContext c,HostedShopRuntime runtime,PlatformAdminRepository platform,CancellationToken ct)=>
        {
            c.Response.Headers.CacheControl="no-store";
            try{
                var data=await(await runtime.OpenAsync(id,ct)).ReadLocalDiscoveryAsync(ct);
                if((await platform.ReadMapPromotionSettingsAsync(id,ct)).Suppressed)data=data with{Items=data.Items.Where(item=>item.NewOrSpecial).Select(item=>item with{DailyDeal=false,Lottery=false,LotteryTerms=null,OfferDescription=null}).ToArray()};
                return Results.Ok(data);
            }
            catch(ShopRegistrationException error){return Results.Problem(error.Message,statusCode:error.StatusCode);}
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
        app.MapGet("/api/shops/{id:int}/local-discovery/image/{product:int}",async(int id,int product,HttpContext c,HostedShopRuntime runtime,CancellationToken ct)=>
        {
            c.Response.Headers.CacheControl="no-store";c.Response.Headers.XContentTypeOptions="nosniff";
            try{
                var catalog=await runtime.OpenAsync(id,ct);
                if(await catalog.GetItemAsync(product,ct,false) is null)return Results.NotFound();
                var image=await catalog.GetImageAsync(product,ct);
                return image is not null&&image.MimeType is "image/png" or "image/jpeg" or "image/webp"?Results.File(image.Path,image.MimeType):Results.NotFound();
            }catch(ShopRegistrationException error){return Results.Problem(error.Message,statusCode:error.StatusCode);}
        }).AllowAnonymous().RequireRateLimiting("public-nearby");
    }
}
