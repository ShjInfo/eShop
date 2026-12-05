using eShop.ServiceDefaults;
using eShop.Shop.API;
using Microsoft.AspNetCore.Authorization;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public static class HostedShopEndpoints
{
    private static readonly object VerifiedMaintenanceAdministrator = new();

    private static bool MatchesHostedOperation(HostedShopOperation operation,string method) => operation switch
    {
        HostedShopOperation.Read or HostedShopOperation.Capability => HttpMethods.IsGet(method),
        HostedShopOperation.Write => HttpMethods.IsPost(method) || HttpMethods.IsPut(method),
        HostedShopOperation.Maintenance => HttpMethods.IsPost(method),
        _ => false
    };

    private static async Task<string?> GetDirectoryRoleAsync(HttpContext context,int id,Guid actor,CancellationToken ct)
    {
        try
        {
            var runtime=context.RequestServices.GetRequiredService<HostedShopRuntime>();
            var catalog=await runtime.OpenAsync(id,ct);
            // Discovering a role must not start schema migrations on an authenticated page load.
            await using var db = new NpgsqlConnection(catalog.ConnectionString);
            await db.OpenAsync(ct);
            if (await ShopStaffAuthorization.IsOwnerAsync(db, actor, ct)) return "Owner";
            return await ShopStaffAuthorization.GetRoleAsync(db,actor,ct,exposeCashier:true);
        }
        catch(Exception error) when(error is NpgsqlException or InvalidDataException or ShopRegistrationException)
        {
            return null;
        }
    }

    private static ShopCatalogRepository Catalog(HttpContext context)=>(ShopCatalogRepository)context.Items[typeof(ShopCatalogRepository)]!;

    public static void MapHostedShops(this WebApplication app)
    {
        app.MapPlatformPosCustomerOrders();
        app.MapGet("/api/shops/directory",async(bool? owned,bool? history,bool? operations,int? shopId,string? search,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            if(await PlatformMessageAccess.CheckAsync(context) is {} denied)return denied;
            context.Response.Headers.CacheControl="no-store";
            var result=new List<ShopDirectoryEntry>();
            Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var actor);
            if((operations==true||owned==true)&&actor==Guid.Empty)
                return Results.Forbid();
            var term=string.IsNullOrWhiteSpace(search)?null:search.Trim();
            var shops=await repository.GetManagedShopsAsync(shopId,ct);
            var hours=await repository.ReadBusinessHoursAsync(shops.Select(shop=>shop.Id).ToArray(),ct);
            var now=DateTimeOffset.UtcNow;
            foreach(var shop in shops)
            {
                if(shop.HostingMode=="self"||shop.ApplicationStatus is 0 or 1 or 3)continue;
                if(history==true?string.IsNullOrEmpty(shop.DatabaseName):shop.IsDisabled||shop.DatabaseProvisioningStatus!=2)continue;
                if(term is not null&&!shop.Name.Contains(term,StringComparison.OrdinalIgnoreCase)&&
                   !shop.CategoryName.Contains(term,StringComparison.OrdinalIgnoreCase))continue;
                var resource=await repository.GetShopOwnershipAsync(shop.Id,ct);
                if(!resource.Active&&history!=true)continue;
                var manage=(await context.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(context.User,resource,OwnershipRequirement.Shop)).Succeeded;
                if(owned==true&&!manage)continue;
                var role = actor != Guid.Empty && (shopId.HasValue || operations == true || owned == true)
                    ? await GetDirectoryRoleAsync(context,shop.Id,actor,ct) : null;
                if(operations==true&&role is null)continue;
                var status=ShopBusinessClock.Evaluate(shop.Id,shop.IsOpen,shop.IsDisabled,hours.GetValueOrDefault(shop.Id)??ShopBusinessHours.Default,now);
                result.Add(new(shop.Id,shop.Name,shop.CategoryName,shop.Address,manage,
                    shop.DirectoryLatitude,shop.DirectoryLongitude, Rating: shop.Rating, IsOpen: status.IsOpen,
                    DeliveryRadiusMeters: shop.DeliveryRadiusMeters, SupportsPickup: shop.SupportsPickup, CoverImageUrl: shop.CoverImageUrl, Announcement: shop.Announcement,
                    Phone: shop.ApplicationStatus == 2 && !shop.IsDisabled ? shop.Phone : null,
                    WeChatId: shop.ApplicationStatus == 2 && !shop.IsDisabled ? shop.WeChatId : null,
                    WeChatQrUrl: shop.ApplicationStatus == 2 && !shop.IsDisabled ? shop.WeChatQrUrl : null,
                    IsStaff: ShopStaffAuthorization.CanUsePos(role), Role: role, Introduction: shop.ApplicationDescription,
                    BusinessHoursMessage: status.Message));
            }
            return Results.Ok(result);
        }).RequireAuthorization("ShopApplicant");
        app.MapGet("/api/shops/{id:int}/cover", async (int id, HttpContext context,
            PlatformAdminRepository repository, CancellationToken ct) =>
        {
            var image = await repository.GetDirectoryCoverAsync(id, ct);
            if (image is null) return Results.NotFound();

            var contentType = Path.GetExtension(image.FileName).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                _ => null
            };
            if (contentType is null) return Results.NotFound();

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(image.Content, contentType);
        }).AllowAnonymous();

        var hosted=app.MapGroup("/api/hosted-shops/{shopId:int}");
        var callbacks = app.MapGroup("/api/hosted-shops/{shopId:int}");
        callbacks.MapShopRefundCallback(CallbackRepositoryAsync);
        callbacks.MapStockPayment(CallbackRepositoryAsync);
        callbacks.MapElectronicReceipts(CallbackRepositoryAsync);
        callbacks.MapShopSettlementCallback(CallbackRepositoryAsync);
        callbacks.MapStorefrontRead(OpenStorefrontAsync);
        var storefrontOwner = app.MapGroup("/api/hosted-shops/{shopId:int}").RequireAuthorization("ShopApplicant");
        storefrontOwner.AddEndpointFilter(async (invocation, next) =>
            await PlatformMessageAccess.CheckAsync(invocation.HttpContext) is { } denied ? denied : await next(invocation));
        storefrontOwner.MapStorefrontOwner(OpenStorefrontAsync);
        var moderation = app.MapGroup("/api/platform/shop-management/{shopId:int}/storefront").RequireAuthorization("PlatformAdmin");
        moderation.MapGet("", async Task<IResult> (HttpContext c) => await RunModeration(c,
            async (repo, _, ct) => Results.Ok(await repo.ReadStorefrontAsync(true, ct))));
        moderation.MapGet("/images/{key:guid}", async (HttpContext c, Guid key) => await RunModeration(c,
            async (repo, _, ct) => await repo.ReadStorefrontImageAsync(key, true, ct) is { } image
                ? Results.File(image.Bytes, image.MimeType) : Results.NotFound()));
        moderation.MapPut("", async Task<IResult> (HttpContext c) => await RunModeration(c,
            async (repo, actor, ct) => Results.Ok(await repo.ModerateStorefrontAsync(actor,
                await ShopProcurementEndpoints.BodyAsync<StorefrontModeration>(c, ct, "装修审核"), ct))));
        static Task<IResult> RunModeration(HttpContext c,
            Func<ShopCatalogRepository,Guid,CancellationToken,Task<IResult>> action) => ShopStorefrontEndpoints.Run(c, async ct =>
        {
            if (await PlatformMessageAccess.CheckAsync(c) is { } denied) return denied;
            var platform = c.RequestServices.GetRequiredService<PlatformAdminRepository>();
            if (!Guid.TryParse(c.User.FindFirst("global_person_id")?.Value, out var actor) ||
                !await platform.IsPlatformAdminAsync(actor, ct)) return Results.Forbid();
            return await action(await OpenStorefrontAsync(c, ct), actor, ct);
        });
        static async Task<ShopCatalogRepository> OpenStorefrontAsync(HttpContext c, CancellationToken ct)
        {
            var id = int.Parse(c.Request.RouteValues["shopId"]!.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
            try { return await c.RequestServices.GetRequiredService<HostedShopRuntime>().OpenAsync(id, ct); }
            catch (ShopRegistrationException error) { throw new ShopOperationException(error.Message, error.StatusCode, "shop_unavailable"); }
        }
        static async Task<ShopOperationsRepository> CallbackRepositoryAsync(HttpContext context, CancellationToken ct)
        {
            var id = int.Parse(context.Request.RouteValues["shopId"]!.ToString()!,
                System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                var catalog = await context.RequestServices.GetRequiredService<HostedShopRuntime>().OpenAsync(id,ct);
                return new ShopOperationsRepository(catalog.ConnectionString);
            }
            catch (ShopRegistrationException error)
            {
                throw new ShopOperationException(error.Message, error.StatusCode, "shop_unavailable");
            }
        }
        var routes=hosted.MapGroup("").RequireAuthorization("ShopApplicant");
        hosted.AddEndpointFilter(async(invocation,next)=>
        {
            var context=invocation.HttpContext;
            var ct=context.RequestAborted;
            context.Response.Headers.CacheControl="no-store";
            context.Response.Headers["X-Content-Type-Options"]="nosniff";
            try
            {
                if(await PlatformMessageAccess.CheckAsync(context) is {} denied)return denied;
                var id=int.Parse(context.Request.RouteValues["shopId"]!.ToString()!,System.Globalization.CultureInfo.InvariantCulture);
                var repo=context.RequestServices.GetRequiredService<PlatformAdminRepository>();
                if(!HttpMethods.IsGet(context.Request.Method)&&context.RequestServices.GetService<eShop.Shop.Backups.BackupStore>() is {} recoveryStore&&recoveryStore.HasRecoveryGate())
                {
                    var recoveryTarget=await context.RequestServices.GetRequiredService<eShop.Shop.Backups.IBackupTargetProvider>().FindAsync(id,ct);
                    if(recoveryTarget is not null&&context.RequestServices.GetRequiredService<eShop.Shop.Backups.ShopBackupEngine>().RecoveryReadOnly(recoveryTarget))
                        return Results.Problem("本店处于恢复核对中，营业写入暂未开放。",statusCode:423);
                }
                var endpoint=context.GetEndpoint();
                var shopOperation=endpoint?.Metadata.GetMetadata<HostedShopOperationMetadata>();
                var authorization=context.RequestServices.GetRequiredService<IAuthorizationService>();
                var runtime=context.RequestServices.GetRequiredService<HostedShopRuntime>();
                if(shopOperation is not null)
                {
                    var operation=shopOperation.Operation;
                    if(!MatchesHostedOperation(operation,context.Request.Method))return Results.Forbid();
                    var administrator=false;
                    if((operation is HostedShopOperation.Capability or HostedShopOperation.Maintenance)
                        && Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var actor)
                        && (await authorization.AuthorizeAsync(context.User,null,"PlatformAdmin")).Succeeded)
                        administrator=await repo.IsPlatformAdminAsync(actor,ct);
                    if(!administrator&&!(await authorization.AuthorizeAsync(context.User,null,"ShopApplicant")).Succeeded)
                        return Results.Forbid();

                    context.Items[typeof(ShopCatalogRepository)]=await runtime.OpenAsync(id,ct);
                    if(administrator)context.Items[VerifiedMaintenanceAdministrator]=true;
                    return await next(invocation);
                }

                var customerOperation=endpoint?.Metadata.GetMetadata<HostedCustomerOperation>();
                var management=context.GetEndpoint()?.Metadata.GetMetadata<HostedManagementOperation>() is not null
                    ||customerOperation is null&&(!HttpMethods.IsGet(context.Request.Method)||context.Request.Query["includeUnpublished"].Any(v=>bool.TryParse(v,out var yes)&&yes));
                if(management&&!(await authorization.AuthorizeAsync(context.User,
                    await repo.GetShopOwnershipAsync(id,ct),OwnershipRequirement.Shop)).Succeeded)return Results.Forbid();
                if(customerOperation?.History==true)
                    context.Items[typeof(HostedShopCommerce)]=new HostedShopCommerce(await runtime.HistoryConnectionAsync(id,ct));
                else
                {
                    var catalog=await runtime.OpenAsync(id,ct);
                    context.Items[typeof(ShopCatalogRepository)]=catalog;
                    if(customerOperation is not null)context.Items[typeof(HostedShopCommerce)]=
                        new HostedShopCommerce(catalog.ConnectionString, HostedCheckoutPayment.BaseUrl(context) is not null);
                }
                return await next(invocation);
            }
            catch(SupplierOperationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
            catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
            catch(ShopOperationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode,type:ex.Type);}
            catch(BadHttpRequestException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
            catch(ArgumentException ex){return Results.Problem(ex.Message,statusCode:400);}
            catch(Exception ex)when(ex is Npgsql.NpgsqlException or InvalidDataException or IOException)
            {
                context.RequestServices.GetRequiredService<ILogger<HostedShopRuntime>>().LogWarning(ex,"Hosted shop request unavailable");
                return Results.Problem("店铺服务暂不可用，请稍后重试或联系平台。",statusCode:503);
            }
        });
        hosted.MapHostedShopOperations(c=>new ShopOperationsRepository(Catalog(c).ConnectionString),
            (c,_)=>Task.FromResult(c.Items.ContainsKey(VerifiedMaintenanceAdministrator)),
            (c,ct)=>c.RequestServices.GetRequiredService<PlatformAdminRepository>()
                .PickupIsOpenAsync(int.Parse(c.Request.RouteValues["shopId"]!.ToString()!),ct));
        routes.MapHostedCommerce();
        routes.MapHostedOrderDisputes(hosted);
        routes.MapHostedDownloads(hosted);
        routes.MapHostedCouriers(hosted);
        routes.MapHostedCleaning(hosted);
        routes.MapHostedMoving(hosted);
        routes.MapHostedRepair(hosted);
        routes.MapHostedCrew(hosted);
        routes.MapHostedDocumentServices(hosted);
        routes.MapHostedReferrals(hosted);
        routes.MapHostedEvents(hosted);
        routes.MapHostedOccasions(hosted);
        routes.MapHostedListingTemplates();
        routes.MapGroup("/api/bundles").WithMetadata(new HostedManagementOperation()).MapBundleOperations(Catalog);
        routes.MapGroup("/api/coupons").WithMetadata(new HostedManagementOperation()).MapCouponOperations(Catalog);
        routes.MapGroup("/api/catalog/suppliers").WithMetadata(new HostedManagementOperation()).MapSupplierOperations(Catalog);
        routes.MapGet("/health",async(HttpContext c,CancellationToken ct)=>
        {
            var shop=await Catalog(c).GetShopAsync(ct);
            return Results.Ok(new{status="Healthy",shopId=shop!.GlobalShopId,shop.ShopInstanceKey});
        });
        routes.MapGet("/api/shop",async(HttpContext c,CancellationToken ct)=>Results.Ok(await Catalog(c).GetShopAsync(ct)));
        routes.MapGet("/api/catalog/items",async(int? pageIndex,int? pageSize,string? name,bool? includeUnpublished,bool? published,string? category,string? brand,string? tag,int? productId,long? supplierId,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Catalog(c).GetItemsAsync(Math.Max(0,pageIndex??0),Math.Clamp(pageSize??10,1,100),name,includeUnpublished??false,ct,published,category,brand,tag,productId,supplierId)));
        routes.MapGet("/api/catalog/items/{id:int}",async(int id,bool? includeUnpublished,HttpContext c,CancellationToken ct)=>
            await Catalog(c).GetItemAsync(id,ct,includeUnpublished??false) is {} item?Results.Ok(item):Results.NotFound());
        routes.MapGet("/api/catalog/catalogbrands",()=>Results.Ok(new[]{new CatalogBrand(1,"本店")}));
        routes.MapGet("/api/catalog/catalogtypes",()=>Results.Ok(new[]{new CatalogType(1,"分店商品")}));
        routes.MapPost("/api/catalog/items",async(ShopCatalogItem item,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Catalog(c).CreateItemAsync(item,ct)));
        routes.MapPut("/api/catalog/items/{id:int}",async(int id,ShopCatalogItem item,HttpContext c,CancellationToken ct)=>
            await Catalog(c).UpdateItemAsync(id,item,ct) is {} updated?Results.Ok(updated):Results.NotFound());
        routes.MapDelete("/api/catalog/items/{id:int}",async(int id,HttpContext c,CancellationToken ct)=>
            await ShopProductDeletion.ExecuteAsync(()=>Catalog(c).DeleteItemAsync(id,ct)));
        routes.MapPost("/api/catalog/items/{id:int}/unpublish",async(int id,HttpContext c,CancellationToken ct)=>
            await Catalog(c).UnpublishItemAsync(id,ct)?Results.NoContent():Results.NotFound());
        routes.MapPost("/api/catalog/items/{id:int}/publish",async(int id,HttpContext c,CancellationToken ct)=>
            await Catalog(c).SetPublicationAsync(id,true,ct)?Results.NoContent():Results.NotFound());
        routes.MapPut("/api/catalog/items/{id:int}/pic",async(int id,HttpContext c,CancellationToken ct)=>
        {
            try
            {
                var item=await Catalog(c).SaveImageAsync(id,c.Request.Headers["X-Image-Variant"].ToString().Trim().ToLowerInvariant(),c.Request.Body,c.Request.ContentType??"application/octet-stream",ct);
                return item is null?Results.NotFound():Results.Ok(item);
            }
            catch(Exception ex)when(ex is ArgumentException or InvalidDataException){return Results.Problem(ex.Message,statusCode:400);}
        });
        routes.MapGet("/api/catalog/items/{id:int}/pic",async(int id,bool? includeUnpublished,HttpContext c,CancellationToken ct)=>
            await Catalog(c).GetImageAsync(id,ct,includeUnpublished??false) is {} image?Results.File(image.Path,image.MimeType,enableRangeProcessing:true):Results.NotFound());
        routes.MapGet("/api/catalog/metadata/{kind}",async(string kind,HttpContext c,CancellationToken ct,string? search=null,int pageIndex=0,int pageSize=50)=>
            Results.Ok(await Catalog(c).GetMetadataAsync(kind,search,pageIndex,pageSize,ct))).WithMetadata(new HostedManagementOperation());
        routes.MapPost("/api/catalog/metadata/categories/copy-tree",async(ShopCategoryCopyRequest request,HttpContext c,CancellationToken ct)=>
            await ShopCatalogMetadataEndpoints.ExecuteAsync(async()=>Results.Ok(await Catalog(c).CopyCategoryTreeAsync(request,ct)))).WithMetadata(new HostedManagementOperation());
        routes.MapPost("/api/catalog/metadata/{kind}",async(string kind,ShopMetadataEdit request,HttpContext c,CancellationToken ct)=>
            await ShopCatalogMetadataEndpoints.ExecuteAsync(async()=>Results.Ok(await Catalog(c).SaveMetadataAsync(kind,null,request.Name,ct,request.ParentId)))).WithMetadata(new HostedManagementOperation());
        routes.MapPut("/api/catalog/metadata/{kind}/{id:long}",async(string kind,long id,ShopMetadataEdit request,HttpContext c,CancellationToken ct)=>
            await ShopCatalogMetadataEndpoints.ExecuteAsync(async()=>Results.Ok(await Catalog(c).SaveMetadataAsync(kind,id,request.Name,ct,request.ParentId)))).WithMetadata(new HostedManagementOperation());
        routes.MapDelete("/api/catalog/metadata/{kind}/{id:long}",async(string kind,long id,HttpContext c,CancellationToken ct)=>
            await ShopCatalogMetadataEndpoints.ExecuteAsync(async()=>await Catalog(c).DeleteMetadataAsync(kind,id,ct)?Results.Ok(true):Results.NotFound())).WithMetadata(new HostedManagementOperation());
        routes.MapGet("/api/catalog/items/{id:int}/images",async(int id,HttpContext c,CancellationToken ct)=>Results.Ok(await Catalog(c).GetGalleryAsync(id,ct))).WithMetadata(new HostedManagementOperation());
        routes.MapGet("/api/catalog/items/{id:int}/gallery",async(int id,HttpContext c,CancellationToken ct)=>
            Results.Ok(await Catalog(c).GetGalleryAsync(id,ct,includeUnpublished:false)));
        routes.MapGet("/api/catalog/items/{id:int}/gallery/{key:guid}",async(int id,Guid key,HttpContext c,CancellationToken ct)=>
            await Catalog(c).GetGalleryImageAsync(id,key,ct,includeUnpublished:false) is {} image
                ? Results.File(image.Path,image.MimeType) : Results.NotFound());
        routes.MapPut("/api/catalog/items/{id:int}/images/{key:guid}",async(int id,Guid key,HttpContext c,CancellationToken ct)=>
            await ShopCatalogMetadataEndpoints.ExecuteAsync(async()=>Results.Ok(await Catalog(c).UploadGalleryImageAsync(id,key,c.Request.Body,ct)))).WithMetadata(new HostedManagementOperation());
        routes.MapPut("/api/catalog/items/{id:int}/images",async(int id,ProductGallerySelection request,HttpContext c,CancellationToken ct)=>
            await ShopCatalogMetadataEndpoints.ExecuteAsync(async()=>await Catalog(c).SetGalleryAsync(id,request,ct)?Results.Ok(true):Results.NotFound())).WithMetadata(new HostedManagementOperation());
        routes.MapGet("/api/catalog/items/{id:int}/images/{key:guid}",async(int id,Guid key,HttpContext c,CancellationToken ct)=>
            await Catalog(c).GetGalleryImageAsync(id,key,ct) is {} image?Results.File(image.Path,image.MimeType):Results.NotFound()).WithMetadata(new HostedManagementOperation());
    }
}
public sealed record ShopDirectoryEntry(
    int Id, string Name, string CategoryName, string Address, bool CanManage,
    double? Latitude = null, double? Longitude = null,
    decimal? Rating = null, bool IsOpen = true,
    int? DeliveryRadiusMeters = null, bool SupportsPickup = false,
    string? CoverImageUrl = null,
    string? Announcement = null, string? Phone = null, string? WeChatId = null, string? WeChatQrUrl = null,
    bool IsStaff = false, string? Role = null, string? Introduction = null, string? BusinessHoursMessage = null);
public sealed record HostedManagementOperation;
