using eShop.ServiceDefaults;
using eShop.Shop.API;
using eShop.Shop.Backups;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

eShop.Shop.API.ShopSchemaMigrator.ValidateResources(typeof(eShop.Shop.API.ShopSchemaMigrator).Assembly);

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddNpgsqlDbContext<ShopDbContext>("shopdb");
builder.Services.AddHostedService<ShopMigrationService>();
builder.AddDefaultAuthentication();
builder.Services.AddOwnedResourceAuthorization();
builder.Services.AddProblemDetails();
builder.Services.Configure<ShopStorageOptions>(builder.Configuration.GetSection(ShopStorageOptions.SectionName));
builder.Services.AddScoped<ShopCatalogRepository>();
builder.AddSingleShopRecovery();
builder.Services.AddHttpClient("PlatformRegistry",client=>client.Timeout=TimeSpan.FromSeconds(5));
builder.Services.AddHttpClient("catalog-api", client => client.BaseAddress = new Uri("http://catalog-api"));

var app = builder.Build();
app.MapDefaultEndpoints();
app.MapShopOperations();
app.MapShopCatalogMetadata();
app.MapShopCatalogGallery();
app.MapShopSuppliers();
app.MapShopCoupons();
app.MapShopBundles();
if (app.Environment.IsDevelopment()) app.UseDeveloperExceptionPage(); else app.UseExceptionHandler();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status423Locked)
    { await Results.Problem(ex.Message, statusCode: ex.StatusCode).ExecuteAsync(context); }
});
app.UseAuthorization();
app.MapSingleShopRecovery();

app.UseShopOwnerAuthorization();

app.MapGet("/api/shop", async (ShopCatalogRepository repository, CancellationToken cancellationToken) =>
    await repository.GetShopAsync(cancellationToken) is { } shop ? Results.Ok(shop) : Results.NotFound());
app.MapGet("/api/shop/categories", async (ShopDbContext db, CancellationToken ct) => Results.Ok(await db.ShopCategories.AsNoTracking().Where(x => x.Published && !x.IsDeleted).OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name).ToListAsync(ct)));
app.MapGet("/api/catalog/categories", async (ShopDbContext db, CancellationToken ct) => Results.Ok(await db.Categories.AsNoTracking().Where(x => x.Published && !x.IsDeleted).OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name).ToListAsync(ct)));
app.MapGet("/api/filter-config", async (ShopDbContext db, CancellationToken ct) => Results.Ok(await db.FilterGroups.AsNoTracking().Include(x => x.Options).Where(x => x.IsEnabled).OrderBy(x => x.DisplayOrder).Select(x => new { x.Id, x.Name, x.Title, x.ControlType, x.DisplayOrder, x.IsEnabled, Options = x.Options.Where(o => o.IsEnabled).OrderBy(o => o.DisplayOrder).ToList() }).ToListAsync(ct)));
app.MapGet("/api/product-attributes/{productKey:guid}", async (Guid productKey, ShopDbContext db, CancellationToken ct) => Results.Ok(await db.ProductAttributes.AsNoTracking().Include(x => x.Values).Where(x => x.ProductKey == productKey && x.IsEnabled).OrderBy(x => x.DisplayOrder).Select(x => new { x.Id, x.Name, x.DisplayOrder, x.IsRequired, Values = x.Values.Where(v => v.IsEnabled).OrderBy(v => v.DisplayOrder).ToList() }).ToListAsync(ct)));
app.MapGet("/api/checkout-attributes", async (ShopDbContext db, CancellationToken ct) => Results.Ok(await db.CheckoutAttributes.AsNoTracking().Include(x => x.Values).Where(x => x.IsEnabled).OrderBy(x => x.DisplayOrder).Select(x => new { x.Id, x.Name, x.TextPrompt, x.ControlType, x.IsRequired, x.ShippableProductRequired, x.DisplayOrder, Values = x.Values.Where(v => v.IsEnabled).OrderBy(v => v.DisplayOrder).ToList() }).ToListAsync(ct)));
app.MapGet("/api/platform/product-attributes/{productKey:guid}", async (Guid productKey, ShopDbContext db, CancellationToken ct) => Results.Ok(await db.ProductAttributes.Include(x => x.Values).Where(x => x.ProductKey == productKey).OrderBy(x => x.DisplayOrder).ToListAsync(ct))).RequireShopOwner();
app.MapPost("/api/platform/product-attributes", async (ProductAttribute request, ShopDbContext db, CancellationToken ct) => { request.Id = 0; foreach (var v in request.Values) v.Id = 0; db.ProductAttributes.Add(request); await db.SaveChangesAsync(ct); return Results.Created($"/api/platform/product-attributes/{request.Id}", request); }).RequireShopOwner();
app.MapGet("/api/platform/checkout-attributes", async (ShopDbContext db, CancellationToken ct) => Results.Ok(await db.CheckoutAttributes.Include(x => x.Values).OrderBy(x => x.DisplayOrder).ToListAsync(ct))).RequireShopOwner();
app.MapPost("/api/platform/checkout-attributes", async (CheckoutAttribute request, ShopDbContext db, CancellationToken ct) => { request.Id = 0; foreach (var v in request.Values) v.Id = 0; db.CheckoutAttributes.Add(request); await db.SaveChangesAsync(ct); return Results.Created($"/api/platform/checkout-attributes/{request.Id}", request); }).RequireShopOwner();
app.MapPut("/api/platform/product-attributes/{id:long}", async (long id, ProductAttribute request, ShopDbContext db, CancellationToken ct) => { var x = await db.ProductAttributes.Include(a => a.Values).FirstOrDefaultAsync(a => a.Id == id, ct); if (x is null) return Results.NotFound(); x.Name = request.Name; x.DisplayOrder = request.DisplayOrder; x.IsRequired = request.IsRequired; x.IsEnabled = request.IsEnabled; db.ProductAttributeValues.RemoveRange(x.Values); x.Values = request.Values.Select(v => new ProductAttributeValue { ProductAttributeId = id, Name = v.Name, PriceAdjustment = v.PriceAdjustment, WeightAdjustment = v.WeightAdjustment, AssociatedProductKey = v.AssociatedProductKey, AssociatedQuantity = v.AssociatedQuantity, IsPreSelected = v.IsPreSelected, DisplayOrder = v.DisplayOrder, IsEnabled = v.IsEnabled }).ToList(); await db.SaveChangesAsync(ct); return Results.Ok(x); }).RequireShopOwner();
app.MapDelete("/api/platform/product-attributes/{id:long}", async (long id, ShopDbContext db, CancellationToken ct) => { var x = await db.ProductAttributes.FindAsync([id], ct); if (x is null) return Results.NotFound(); db.ProductAttributes.Remove(x); await db.SaveChangesAsync(ct); return Results.NoContent(); }).RequireShopOwner();
app.MapGet("/api/platform/product-combinations/{productKey:guid}", async (Guid productKey, ShopDbContext db, CancellationToken ct) => Results.Ok(await db.ProductAttributeCombinations.Where(x => x.ProductKey == productKey).OrderBy(x => x.Id).ToListAsync(ct))).RequireShopOwner();
app.MapPost("/api/platform/product-combinations", async (ProductAttributeCombination request, ShopDbContext db, CancellationToken ct) => { request.Id = 0; db.ProductAttributeCombinations.Add(request); await db.SaveChangesAsync(ct); return Results.Created($"/api/platform/product-combinations/{request.Id}", request); }).RequireShopOwner();
app.MapPut("/api/platform/product-combinations/{id:long}", async (long id, ProductAttributeCombination request, ShopDbContext db, CancellationToken ct) => { var x = await db.ProductAttributeCombinations.FindAsync([id], ct); if (x is null) return Results.NotFound(); x.AttributesJson = request.AttributesJson; x.OverriddenPrice = request.OverriddenPrice; x.StockQuantity = request.StockQuantity; x.Sku = request.Sku; x.IsEnabled = request.IsEnabled; await db.SaveChangesAsync(ct); return Results.Ok(x); }).RequireShopOwner();
app.MapDelete("/api/platform/product-combinations/{id:long}", async (long id, ShopDbContext db, CancellationToken ct) => { var x = await db.ProductAttributeCombinations.FindAsync([id], ct); if (x is null) return Results.NotFound(); db.ProductAttributeCombinations.Remove(x); await db.SaveChangesAsync(ct); return Results.NoContent(); }).RequireShopOwner();
app.MapPut("/api/platform/checkout-attributes/{id:long}", async (long id, CheckoutAttribute request, ShopDbContext db, CancellationToken ct) => { var x = await db.CheckoutAttributes.Include(a => a.Values).FirstOrDefaultAsync(a => a.Id == id, ct); if (x is null) return Results.NotFound(); x.Name = request.Name; x.TextPrompt = request.TextPrompt; x.ControlType = request.ControlType; x.IsRequired = request.IsRequired; x.ShippableProductRequired = request.ShippableProductRequired; x.IsTaxExempt = request.IsTaxExempt; x.TaxCategoryId = request.TaxCategoryId; x.DisplayOrder = request.DisplayOrder; x.IsEnabled = request.IsEnabled; db.CheckoutAttributeValues.RemoveRange(x.Values); x.Values = request.Values.Select(v => new CheckoutAttributeValue { CheckoutAttributeId = id, Name = v.Name, PriceAdjustment = v.PriceAdjustment, WeightAdjustment = v.WeightAdjustment, IsPreSelected = v.IsPreSelected, DisplayOrder = v.DisplayOrder, IsEnabled = v.IsEnabled }).ToList(); await db.SaveChangesAsync(ct); return Results.Ok(x); }).RequireShopOwner();
app.MapDelete("/api/platform/checkout-attributes/{id:long}", async (long id, ShopDbContext db, CancellationToken ct) => { var x = await db.CheckoutAttributes.FindAsync([id], ct); if (x is null) return Results.NotFound(); db.CheckoutAttributes.Remove(x); await db.SaveChangesAsync(ct); return Results.NoContent(); }).RequireShopOwner();
app.MapPost("/api/pricing/calculate", async (PricingRequest request, ShopDbContext db, IHttpClientFactory httpClientFactory, CancellationToken ct) =>
{
    var valueIds = request.Items.SelectMany(x => x.AttributeValueIds).Concat(request.CheckoutAttributeValueIds).Distinct().ToArray();
    var productValues = await db.ProductAttributeValues.AsNoTracking().Where(x => valueIds.Contains(x.Id) && x.IsEnabled).ToListAsync(ct);
    var checkoutValues = await db.CheckoutAttributeValues.AsNoTracking().Where(x => request.CheckoutAttributeValueIds.Contains(x.Id) && x.IsEnabled).ToListAsync(ct);
    var tiers = await db.TierPrices.AsNoTracking().Where(x => request.Items.Select(i => i.ProductKey).Contains(x.ProductKey) && request.Items.Select(i => i.ShopId).Contains(x.ShopId) && x.CurrencyCode == request.CurrencyCode).ToListAsync(ct);
    var discounts = await db.Discounts.AsNoTracking().Where(x => x.Published && (!x.StartDateUtc.HasValue || x.StartDateUtc <= DateTime.UtcNow) && (!x.EndDateUtc.HasValue || x.EndDateUtc >= DateTime.UtcNow)).ToListAsync(ct);
    var rules = await db.DiscountProductRules.AsNoTracking().Where(x => discounts.Select(d => d.Id).Contains(x.DiscountId)).ToListAsync(ct);
    var lines = new List<PricingLineResult>();
    foreach (var item in request.Items)
    {
        var selected = productValues.Where(v => item.AttributeValueIds.Contains(v.Id)).ToArray();
        var adjustment = selected.Sum(v => v.PriceAdjustment);
        var associatedAdjustment = 0m;
        var catalogClient = httpClientFactory.CreateClient("catalog-api");
        foreach (var associatedKey in selected.Where(v => v.AssociatedProductKey.HasValue))
        {
            try
            {
                var associated = await catalogClient.GetFromJsonAsync<CatalogPriceResponse>($"/api/catalog/items/key/{associatedKey.AssociatedProductKey}?api-version=2.0", ct);
                associatedAdjustment += (associated?.Price ?? 0m) * Math.Max(1, associatedKey.AssociatedQuantity);
            }
            catch (HttpRequestException) { }
        }
        adjustment += associatedAdjustment;
        var combination = string.IsNullOrWhiteSpace(item.CombinationJson) ? null : await db.ProductAttributeCombinations.AsNoTracking().FirstOrDefaultAsync(x => x.ProductKey == item.ProductKey && x.AttributesJson == item.CombinationJson && x.IsEnabled, ct);
        var combinationAdjustment = combination?.OverriddenPrice is decimal overridePrice ? overridePrice - item.UnitPrice : 0m;
        var baseUnit = combination?.OverriddenPrice ?? item.UnitPrice + adjustment;
        var tier = tiers.Where(x => x.ProductKey == item.ProductKey && x.ShopId == item.ShopId && x.Quantity <= item.Quantity).OrderByDescending(x => x.Quantity).FirstOrDefault();
        var tierUnit = tier?.Price ?? baseUnit;
        var tierDiscount = Math.Max(0, baseUnit - tierUnit) * item.Quantity;
        var applicable = discounts.Where(d => rules.Any(r => r.DiscountId == d.Id && r.ProductKey == item.ProductKey) || !rules.Any(r => r.DiscountId == d.Id));
        var discount = Math.Min(tierUnit * item.Quantity, applicable.Sum(d => d.UsePercentage ? tierUnit * item.Quantity * d.DiscountPercentage / 100m : d.DiscountAmount));
        lines.Add(new PricingLineResult(item.ProductKey, item.Quantity, item.UnitPrice, adjustment, combinationAdjustment, tierDiscount, discount, Math.Max(0, tierUnit - discount / Math.Max(1, item.Quantity)), Math.Max(0, tierUnit * item.Quantity - discount)));
    }
    var subtotal = lines.Sum(x => x.LineTotal + x.DiscountAmount);
    var checkout = checkoutValues.Sum(x => x.PriceAdjustment);
    var gift = Math.Clamp(request.GiftCardAmount, 0, subtotal + checkout);
    var points = Math.Clamp(request.RewardPointsAmount, 0, subtotal + checkout - gift);
    var payable = Math.Max(0, subtotal + checkout - gift - points + Math.Max(0, request.FreightAmount));
    return Results.Ok(new PricingResult(request.CurrencyCode, subtotal, lines.Sum(x => x.AttributeAdjustment * x.Quantity), lines.Sum(x => x.TierPriceDiscount), lines.Sum(x => x.DiscountAmount), checkout, gift, points, Math.Max(0, request.FreightAmount), payable, lines));
});

app.MapGet("/api/platform/filter-config", async (ShopDbContext db, CancellationToken ct) => Results.Ok(await db.FilterGroups.Include(x => x.Options).OrderBy(x => x.DisplayOrder).ToListAsync(ct))).RequireShopOwner();
app.MapPost("/api/platform/filter-config", async (FilterGroup request, ShopDbContext db, CancellationToken ct) => { request.Id = 0; request.CreatedOnUtc = request.UpdatedOnUtc = DateTime.UtcNow; foreach (var option in request.Options) option.Id = 0; db.FilterGroups.Add(request); await db.SaveChangesAsync(ct); return Results.Created($"/api/platform/filter-config/{request.Id}", request); }).RequireShopOwner();
app.MapPut("/api/platform/filter-config/{id:long}", async (long id, FilterGroup request, ShopDbContext db, CancellationToken ct) => { var group = await db.FilterGroups.Include(x => x.Options).FirstOrDefaultAsync(x => x.Id == id, ct); if (group is null) return Results.NotFound(); group.Name = request.Name; group.Title = request.Title; group.ControlType = request.ControlType; group.DisplayOrder = request.DisplayOrder; group.IsEnabled = request.IsEnabled; group.UpdatedOnUtc = DateTime.UtcNow; db.FilterOptions.RemoveRange(group.Options); group.Options = request.Options.Select(o => new FilterOption { FilterGroupId = id, Value = o.Value, Label = o.Label, DisplayOrder = o.DisplayOrder, IsEnabled = o.IsEnabled }).ToList(); await db.SaveChangesAsync(ct); return Results.Ok(group); }).RequireShopOwner();
app.MapDelete("/api/platform/filter-config/{id:long}", async (long id, ShopDbContext db, CancellationToken ct) => { var group = await db.FilterGroups.FindAsync([id], ct); if (group is null) return Results.NotFound(); db.FilterGroups.Remove(group); await db.SaveChangesAsync(ct); return Results.NoContent(); }).RequireShopOwner();
app.MapPost("/api/catalog/categories", async (Category request, ShopDbContext db, CancellationToken ct) => { request.Id = 0; request.CategoryKey = request.CategoryKey == Guid.Empty ? Guid.NewGuid() : request.CategoryKey; request.CreatedOnUtc = request.UpdatedOnUtc = DateTime.UtcNow; db.Categories.Add(request); await db.SaveChangesAsync(ct); return Results.Created($"/api/catalog/categories/{request.Id}", request); }).RequireShopOwner();
app.MapPut("/api/catalog/categories/{id:long}", async (long id, Category request, ShopDbContext db, CancellationToken ct) => { var x = await db.Categories.FindAsync([id], ct); if (x is null) return Results.NotFound(); x.Name=request.Name; x.Description=request.Description; x.ParentCategoryId=request.ParentCategoryId; x.DisplayOrder=request.DisplayOrder; x.Published=request.Published; x.IsDeleted=request.IsDeleted; x.UpdatedOnUtc=DateTime.UtcNow; await db.SaveChangesAsync(ct); return Results.Ok(x); }).RequireShopOwner();
app.MapDelete("/api/catalog/categories/{id:long}", async (long id, ShopDbContext db, CancellationToken ct) => { var x = await db.Categories.FindAsync([id], ct); if (x is null) return Results.NotFound(); x.IsDeleted=true; x.UpdatedOnUtc=DateTime.UtcNow; await db.SaveChangesAsync(ct); return Results.NoContent(); }).RequireShopOwner();
app.MapGet("/api/catalog/feedback", async (Guid? productKey, ShopDbContext db, CancellationToken ct) => Results.Ok(await db.ProductFeedbacks.AsNoTracking().Where(x => !x.IsDeleted && (productKey == null || x.ProductKey == productKey) && x.IsPublished).OrderByDescending(x => x.CreatedOnUtc).ToListAsync(ct)));
app.MapPost("/api/catalog/feedback", async (ProductFeedback request, ShopDbContext db, CancellationToken ct) => { if (request.Rating is < 1 or > 5) return Results.BadRequest("评分必须为1到5"); request.Id=0; request.CreatedOnUtc=DateTime.UtcNow; request.IsPublished=true; db.ProductFeedbacks.Add(request); await db.SaveChangesAsync(ct); return Results.Created($"/api/catalog/feedback/{request.Id}", request); }).RequireAuthorization();
app.MapPut("/api/catalog/feedback/{id:long}/reply", async (long id, FeedbackReplyRequest request, ShopDbContext db, CancellationToken ct) => { var x=await db.ProductFeedbacks.FindAsync([id],ct); if(x is null)return Results.NotFound(); x.Reply=request.Reply; x.RepliedOnUtc=DateTime.UtcNow; await db.SaveChangesAsync(ct); return Results.Ok(x); }).RequireShopOwner();
app.MapGet("/api/shop/shipping-methods", async (ShopDbContext db, CancellationToken ct) => Results.Ok(await db.ShippingMethods.AsNoTracking().OrderBy(x=>x.DisplayOrder).ToListAsync(ct)));
app.MapPost("/api/shop/pricing/quote", async (PricingQuoteRequest request, ShopDbContext db, CancellationToken ct) =>
{
    var now = DateTime.UtcNow;
    var productKeys = request.Items.Select(x=>x.ProductKey).ToArray();
    var tiers = await db.TierPrices.AsNoTracking().ToListAsync(ct); tiers = tiers.Where(x=>productKeys.Contains(x.ProductKey) && x.CurrencyCode==request.CurrencyCode && x.Quantity>0 && (!x.StartDateUtc.HasValue || x.StartDateUtc<=now) && (!x.EndDateUtc.HasValue || x.EndDateUtc>=now)).ToList();
    var discounts = (await db.Discounts.AsNoTracking().ToListAsync(ct)).Where(x=>x.Published && (!x.StartDateUtc.HasValue || x.StartDateUtc<=now) && (!x.EndDateUtc.HasValue || x.EndDateUtc>=now) && (!x.RequiresCouponCode || x.CouponCode==request.CouponCode) && (x.ShopId==null || request.Items.Select(i=>i.ShopKey).Contains(x.ShopId.Value))).ToList();
    var productRules = (await db.DiscountProductRules.AsNoTracking().ToListAsync(ct)).Where(x=>discounts.Select(d=>d.Id).Contains(x.DiscountId) && productKeys.Contains(x.ProductKey)).ToList();
    var lines = request.Items.Select(item => { var tier=tiers.Where(x=>x.ProductKey==item.ProductKey && x.ShopId==item.ShopKey && x.Quantity>=item.Quantity).OrderByDescending(x=>x.Quantity).FirstOrDefault(); var unit=tier?.Price ?? item.UnitPrice; var amount=unit*item.Quantity; var ds=discounts.Where(d=>(d.ShopId==null || d.ShopId==item.ShopKey) && (!productRules.Any(r=>r.DiscountId==d.Id) || productRules.Any(r=>r.DiscountId==d.Id && r.ProductKey==item.ProductKey))); var disc=ds.Sum(d=>d.UsePercentage ? amount*d.DiscountPercentage/100m : d.DiscountAmount); return new { item.ShopKey,item.ProductKey,item.Quantity,OriginalAmount=item.UnitPrice*item.Quantity,TierPriceDiscount=Math.Max(0,(item.UnitPrice-unit)*item.Quantity),DiscountAmount=Math.Min(amount,disc),NetAmount=Math.Max(0,amount-disc)}; }).ToArray();
    var subtotal=lines.Sum(x=>x.NetAmount); var gift=0m; if(request.GiftCardKey is not null){ var card=await db.GiftCards.AsNoTracking().SingleOrDefaultAsync(x=>x.GiftCardKey==request.GiftCardKey && x.Status==1 && x.ExpiresOnUtc>now,ct); gift=card is null?0:Math.Min(card.RemainingAmount,subtotal); } return Results.Ok(new { CurrencyCode=request.CurrencyCode, Subtotal=lines.Sum(x=>x.OriginalAmount), TierPriceDiscountAmount=lines.Sum(x=>x.TierPriceDiscount), DiscountAmount=lines.Sum(x=>x.DiscountAmount), GiftCardAmount=gift, RewardPointsAmount=Math.Min(request.RewardPointsAmount,Math.Max(0,subtotal-gift)), PayableAmount=Math.Max(0,subtotal-gift-request.RewardPointsAmount), Shops=lines.GroupBy(x=>x.ShopKey).Select(g=>new { ShopKey=g.Key, Subtotal=g.Sum(x=>x.OriginalAmount), TierPriceDiscountAmount=g.Sum(x=>x.TierPriceDiscount), DiscountAmount=g.Sum(x=>x.DiscountAmount), PayableAmount=g.Sum(x=>x.NetAmount) }).ToArray() });
}).RequireAuthorization();
app.MapPost("/api/shop/shipments", async (Shipment request, ShopDbContext db, CancellationToken ct) => { request.Id=0; request.CreatedOnUtc=DateTime.UtcNow; db.Shipments.Add(request); await db.SaveChangesAsync(ct); return Results.Created($"/api/shop/shipments/{request.Id}",request); }).RequireShopOwner();
app.MapGet("/api/shop/shipments", async (Guid? shopOrderKey, ShopDbContext db, CancellationToken ct) => Results.Ok(await db.Shipments.AsNoTracking().Where(x=>shopOrderKey==null || x.ShopOrderKey==shopOrderKey).OrderByDescending(x=>x.CreatedOnUtc).ToListAsync(ct))).RequireShopOwner();
app.MapPut("/api/shop/shipments/{id:long}/dispatch", async (long id, DispatchShipmentRequest request, ShopDbContext db, CancellationToken ct) => { var x=await db.Shipments.FindAsync([id],ct); if(x is null)return Results.NotFound(); x.TrackingNumber=request.TrackingNumber; x.ShippedDateUtc=DateTime.UtcNow; if(request.DeliveryDateUtc is not null)x.DeliveryDateUtc=request.DeliveryDateUtc; await db.SaveChangesAsync(ct); return Results.Ok(x); }).RequireShopOwner();
app.MapGet("/api/shop/inventory", async (Guid? shopId, ShopDbContext db, CancellationToken ct) => Results.Ok(await db.InventoryItems.AsNoTracking().Where(x=>shopId==null || x.ShopId==shopId).OrderBy(x=>x.ProductKey).ToListAsync(ct))).RequireShopOwner();
app.MapPost("/api/shop/inventory/{id:long}/adjust", async (long id, InventoryAdjustmentRequest request, ShopDbContext db, CancellationToken ct) => { var item=await db.InventoryItems.FindAsync([id],ct); if(item is null)return Results.NotFound(); item.QuantityOnHand += request.Quantity; item.QuantityAvailable=item.QuantityOnHand-item.QuantityReserved; item.UpdatedOnUtc=DateTime.UtcNow; db.InventoryTransactions.Add(new InventoryTransaction { InventoryItemId=id, TransactionType=request.TransactionType, Quantity=request.Quantity, IdempotencyKey=request.IdempotencyKey ?? Guid.NewGuid().ToString("N"), Description=request.Description, CreatedOnUtc=DateTime.UtcNow }); await db.SaveChangesAsync(ct); return Results.Ok(item); }).RequireShopOwner();
app.MapPut("/api/shop", async (ShopUpdateRequest request, ShopDbContext db, CancellationToken ct) => { var shop = await db.Shops.OrderBy(x => x.Id).FirstOrDefaultAsync(ct); if (shop is null) return Results.NotFound(); if (!string.IsNullOrWhiteSpace(request.Name)) shop.Name = request.Name.Trim(); if (request.ShopCategoryId is not null && !await db.ShopCategories.AnyAsync(x => x.Id == request.ShopCategoryId && x.Published && !x.IsDeleted, ct)) return Results.BadRequest("店铺类型无效"); shop.ShopCategoryId = request.ShopCategoryId; await db.SaveChangesAsync(ct); return Results.Ok(shop); }).RequireShopOwner();

app.MapPost("/api/shop/orders/mirror", async (ShopOrderMirror request, ShopDbContext db, CancellationToken ct) => { db.ShopOrders.Add(request); await db.SaveChangesAsync(ct); return Results.Ok(request); }).RequireShopOwner();

app.MapGet("/api/catalog/items", async (int? pageIndex, int? pageSize, string? name, bool? includeUnpublished, bool? published, string? category, string? brand, string? tag, int? productId, long? supplierId,
    HttpContext httpContext, ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (includeUnpublished == true && !await IsShopOwnerAsync(httpContext, repository, cancellationToken))
        return httpContext.User.Identity?.IsAuthenticated == true ? Results.Forbid() : Results.Unauthorized();
    return Results.Ok(await repository.GetItemsAsync(
        Math.Max(0, pageIndex ?? 0), Math.Clamp(pageSize ?? 10, 1, 100), name,
        includeUnpublished ?? false, cancellationToken,published,category,brand,tag,productId,supplierId));
});

app.MapGet("/api/catalog/items/{id:int}", async (int id, ShopCatalogRepository repository, CancellationToken cancellationToken) =>
    await repository.GetItemAsync(id, cancellationToken) is { } item ? Results.Ok(item) : Results.NotFound());

app.MapGet("/api/catalog/catalogbrands", () => Results.Ok(new[] { new CatalogBrand(1, "本店") }));
app.MapGet("/api/catalog/catalogtypes", () => Results.Ok(new[] { new CatalogType(1, "分店商品") }));

app.MapPost("/api/catalog/items", async (ShopCatalogItem item, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return Results.Ok(await repository.CreateItemAsync(item, cancellationToken));
}).RequireAuthorization().AddEndpointFilter(ShopSupplierEndpoints.ProductFilterAsync);

app.MapPut("/api/catalog/items/{id:int}", async (int id, ShopCatalogItem item, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await repository.UpdateItemAsync(id, item, cancellationToken) is { } updated ? Results.Ok(updated) : Results.NotFound();
}).RequireAuthorization().AddEndpointFilter(ShopSupplierEndpoints.ProductFilterAsync);

app.MapDelete("/api/catalog/items/{id:int}", async (int id, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await ShopProductDeletion.ExecuteAsync(()=>repository.DeleteItemAsync(id,cancellationToken));
}).RequireAuthorization();
app.MapPost("/api/catalog/items/{id:int}/unpublish", async (int id, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await repository.UnpublishItemAsync(id,cancellationToken) ? Results.NoContent() : Results.NotFound();
}).RequireAuthorization();
app.MapPost("/api/catalog/items/{id:int}/publish", async (int id, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    return await repository.SetPublicationAsync(id,true,cancellationToken) ? Results.NoContent() : Results.NotFound();
}).RequireAuthorization();

app.MapPut("/api/catalog/items/{id:int}/pic", async (int id, HttpRequest request, HttpContext httpContext,
    ShopCatalogRepository repository, CancellationToken cancellationToken) =>
{
    if (!await IsShopOwnerAsync(httpContext, repository, cancellationToken)) return Results.Forbid();
    var variant = request.Headers["X-Image-Variant"].ToString().Trim().ToLowerInvariant();
    try
    {
        var item = await repository.SaveImageAsync(id, variant, request.Body,
            request.ContentType ?? "application/octet-stream", cancellationToken);
        return item is null ? Results.NotFound() : Results.Ok(item);
    }
    catch (Exception exception) when (exception is ArgumentException or InvalidDataException)
    {
        return Results.BadRequest(new ProblemDetails { Detail = exception.Message });
    }
}).RequireAuthorization();

app.MapGet("/api/catalog/items/{id:int}/pic", async (int id, ShopCatalogRepository repository, CancellationToken cancellationToken) =>
    await repository.GetImageAsync(id, cancellationToken) is { } image
        ? Results.File(image.Path, image.MimeType, enableRangeProcessing: true)
        : Results.NotFound());

app.Run();


static async Task<bool> IsShopOwnerAsync(HttpContext context, ShopCatalogRepository repository, CancellationToken cancellationToken)
{
    var resource = await repository.GetOwnershipAsync(cancellationToken);
    return (await context.RequestServices.GetRequiredService<IAuthorizationService>()
        .AuthorizeAsync(context.User, resource, OwnershipRequirement.Shop)).Succeeded;
}
