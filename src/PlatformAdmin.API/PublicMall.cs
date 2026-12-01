using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record PublicMallProduct(int ShopId,int ProductId,string Name,decimal Price,string CurrencyCode,bool HasImage)
{
    public eShop.ProductDisplay.ProductDisplayInput? Display { get; init; }
}
public sealed record PublicMallPage(PublicMallProduct[] Items,int? NextShopId,int? NextProductId,bool Partial=false);
public static class PublicMallEndpoints
{
    public static void MapPublicMall(this WebApplication app)
    {
        var routes=app.MapGroup("/api/public/mall").AllowAnonymous().RequireRateLimiting("public-nearby");
        routes.AddEndpointFilter(async(c,next)=>{c.HttpContext.Response.Headers.CacheControl="no-store";return await next(c);});
        routes.MapGet("/shops/{shop:int}/products/{product:int}/reviews",async(int shop,int product,HostedShopRuntime runtime,CancellationToken ct,int page=0)=>{
            if(page<0)return Results.BadRequest();
            try{
                var catalog=await runtime.OpenAsync(shop,ct);
                // OpenAsync verifies the shop is operating. The review query verifies publication;
                // anonymous reads never include the viewer's private review draft or person identifier.
                return Results.Ok(await new HostedShopCommerce(catalog.ConnectionString).GetReviewsAsync(product,null,page,ct));
            }catch(ShopRegistrationException e){return Results.Problem(e.Message,statusCode:e.StatusCode);}
        });
        routes.MapGet("/shops/{shop:int}/navigation",async(int shop,HostedShopRuntime runtime,CancellationToken ct)=>{
            try{return Results.Ok(await (await runtime.OpenAsync(shop,ct)).PublicShopNavigationAsync(ct));}
            catch(ShopRegistrationException e){return Results.Problem(e.Message,statusCode:e.StatusCode);}
        });
        routes.MapGet("/shops/{shop:int}/bundles",async(int shop,HostedShopRuntime runtime,CancellationToken ct)=>{
            try{var catalog=await runtime.OpenAsync(shop,ct);return Results.Ok(await new HostedShopCommerce(catalog.ConnectionString).GetBundlesAsync(ct));}
            catch(ShopRegistrationException e){return Results.Problem(e.Message,statusCode:e.StatusCode);}
        });
        routes.MapGet("/shops/{shop:int}/catalog",async(int shop,HostedShopRuntime runtime,CancellationToken ct,int pageIndex=0,int pageSize=20,string? name=null,string? category=null,string? brand=null,int? productId=null)=>{
            if(pageIndex<0||pageSize is <1 or >100||name?.Length>120||category?.Length>120||brand?.Length>120||productId is <=0)return Results.BadRequest();
            try{
                var page=await (await runtime.OpenAsync(shop,ct)).GetItemsAsync(pageIndex,pageSize,name,false,ct,category:category,brand:brand,productId:productId);
                return Results.Ok(new{page.PageIndex,page.PageSize,page.Count,Data=page.Data.Select(p=>new{p.Id,p.Name,p.Description,p.Price,p.AvailableStock,p.ProductKey,p.Published,p.Variants,p.CatalogTypeId,p.CatalogTypeName,p.CatalogBrandId,p.CatalogBrandName,p.Tags})});
            }catch(ShopRegistrationException e){return Results.Problem(e.Message,statusCode:e.StatusCode);}
        });
        routes.MapGet("/products",async(HttpContext http,PlatformAdminRepository platform,HostedShopRuntime runtime,CancellationToken ct)=>{
            var query=http.Request.Query;int shop=0,product=0,selectedShop=0,selectedProduct=0;
            if(query.ContainsKey("afterShop")&&(!int.TryParse(query["afterShop"],out shop)||shop<0)
                ||query.ContainsKey("afterProduct")&&(!int.TryParse(query["afterProduct"],out product)||product<0)
                ||query.ContainsKey("shop")&&(!int.TryParse(query["shop"],out selectedShop)||selectedShop<=0)
                ||query.ContainsKey("product")&&(!int.TryParse(query["product"],out selectedProduct)||selectedProduct<=0||selectedShop<=0)
                ||selectedShop>0&&shop>0&&shop!=selectedShop||shop==0&&product!=0||query["q"].ToString().Length>120||query["category"].ToString().Length>120)return Results.BadRequest();
            var items=new List<PublicMallProduct>();var partial=false;var lastShop=shop;var lastProduct=product;
            var shops=await platform.PublicMallShopsAsync(shop,ct,selectedShop);
            foreach(var id in shops){
                try{
                    var catalog=await runtime.OpenAsync(id,ct);
                    var rows=await catalog.PublicMallProductsAsync(id==shop?product:0,25-items.Count,query["q"].ToString(),ct,selectedProduct,query["category"].ToString());
                    var currency=(await catalog.GetShopAsync(ct))?.DefaultCurrencyCode??"";
                    foreach(var row in rows){
                        if(items.Count==24)return Results.Ok(new PublicMallPage(items.ToArray(),lastShop,lastProduct,partial));
                        items.Add(new(id,row.Id,row.Name,row.Price,currency,row.HasImage){Display=row.Display});lastShop=id;lastProduct=row.Id;
                    }
                    lastShop=id;lastProduct=int.MaxValue;
                }catch(Exception e)when(e is ShopRegistrationException or NpgsqlException or InvalidDataException){partial=true;}
            }
            // Bound work per request while keeping every later shop reachable, including through empty pages.
            return Results.Ok(new PublicMallPage(items.ToArray(),shops.Length==25?shops[^1]:null,shops.Length==25?int.MaxValue:null,partial));
        });
        routes.MapGet("/shops/{shop:int}/products/{product:int}",async(int shop,int product,HostedShopRuntime runtime,CancellationToken ct)=>{
            try{
                var catalog=await runtime.OpenAsync(shop,ct);var item=await catalog.GetItemAsync(product,ct,false);
                if(item is null)return Results.NotFound();var summary=await catalog.GetShopAsync(ct);
                var images=new List<object>();
                foreach(var photo in await catalog.GetGalleryAsync(product,ct,false)){
                    var file=await catalog.GetGalleryImageAsync(product,photo.ImageKey,ct,false);
                    if(file?.MimeType is "image/png" or "image/jpeg" or "image/webp")images.Add(new{photo.ImageKey,photo.IsPrimary,photo.DisplayOrder});
                }
                // Explicit public fields: never serialize supplier or purchasing metadata.
                return Results.Ok(new{ShopName=summary?.Name,CurrencyCode=summary?.DefaultCurrencyCode,Images=images,Product=new{
                    item.Id,item.Name,item.Price,item.AvailableStock,item.ProductKey,item.Published,item.Description,item.Variants,item.CatalogTypeName,item.CatalogBrandName,item.Tags
                }});
            }catch(ShopRegistrationException e){return Results.Problem(e.Message,statusCode:e.StatusCode);}
        });
    }
}
public sealed partial class PlatformAdminRepository
{
    internal async Task<int[]> PublicMallShopsAsync(int afterShop,CancellationToken ct,int selectedShop=0)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        return(await db.QueryAsync<int>(new CommandDefinition("""
            SELECT s.Id FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId AND p.Active AND NOT p.Deleted
            JOIN LATERAL(SELECT a.Status,a.HostingMode FROM dbo.ShopApplication a WHERE a.ShopId=s.Id
                ORDER BY a.CreatedOnUtc DESC,a.Id DESC LIMIT 1) app ON app.Status=2 AND app.HostingMode='platform'
            WHERE NOT s.IsDisabled AND s.DatabaseProvisioningStatus=2 AND s.Id>=@afterShop AND (@selectedShop=0 OR s.Id=@selectedShop) ORDER BY s.Id LIMIT 25
            """,new{afterShop,selectedShop},cancellationToken:ct))).ToArray();
    }
}
