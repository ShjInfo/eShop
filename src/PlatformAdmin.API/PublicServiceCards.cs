using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record PublicShopCard(int Id,string Name,string CategoryName,string Address,string? Introduction,string? Announcement,
    double? Latitude,double? Longitude,bool IsOpen,string? BusinessHoursMessage,string? Phone,string? WeChatId)
{
    public string TemplateId {get;init;}="plain-white";
    public DateTimeOffset? ThemeRefreshAt {get;init;}
    public Guid? LogoDesignId {get;init;}
    public Guid? LeafletDesignId {get;init;}
}
public sealed record PublicShopCardPage(int Total,PublicShopCard[] Items);
public static class PublicServiceCardEndpoints
{
    public static void MapPublicServiceCards(this WebApplication app)
    {
        var routes=app.MapGroup("/api/public/cards").AllowAnonymous();
        routes.AddEndpointFilter(async(request,next)=>{request.HttpContext.Response.Headers.CacheControl="no-store";return await next(request);});
        routes.MapGet("/shops",async(HttpContext c,PlatformAdminRepository repo,CancellationToken ct)=>
        {
            var page=1;if(c.Request.Query.ContainsKey("page")&&(!int.TryParse(c.Request.Query["page"],out page)||page is <1 or >50000))return Results.BadRequest();
            return Results.Ok(await repo.ReadPublicShopCardsAsync(null,page,ct));
        });
        routes.MapGet("/templates",()=>Results.Ok(eShop.ShopCards.ShopCardTemplates.All));
        routes.MapGet("/shops/{id:int}",async(int id,PlatformAdminRepository repo,HttpContext http,CancellationToken ct)=>{
            var card=(await repo.ReadPublicShopCardsAsync(id,1,ct)).Items.FirstOrDefault();
            if(card is null)return Results.NotFound();
            var style=await repo.EffectiveCardStyleAsync(id,ct);
            if(http.RequestServices.GetService<HostedShopRuntime>() is {} runtime){
                try{var catalog=await runtime.OpenAsync(id,ct);var storefront=await catalog.ReadStorefrontAsync(false,ct);
                    if(!storefront.Hidden)card=card with{LogoDesignId=await catalog.ReadActiveDesignImageAsync("logo",0,ct) is null?null:(await catalog.ReadDesignTargetAsync("logo",0,ct)).ImageId,LeafletDesignId=await catalog.ReadActiveDesignImageAsync("leaflet",0,ct) is null?null:(await catalog.ReadDesignTargetAsync("leaflet",0,ct)).ImageId};
                }catch(Exception e)when(e is ShopRegistrationException or eShop.Shop.API.ShopOperationException or InvalidOperationException or NpgsqlException){/* Optional design assets do not hide public shop facts. */}
            }
            return Results.Ok(card with{TemplateId=style.Id,ThemeRefreshAt=style.RefreshAt});
        });
        routes.MapGet("/communities/{id:guid}",async(Guid id,PlatformAdminRepository repo,CancellationToken ct)=>
            await repo.ReadPublicCommunityCardAsync(id,ct) is {} card?Results.Ok(card):Results.NotFound());
    }
}
public sealed partial class PlatformAdminRepository
{
    internal async Task<PublicShopCardPage> ReadPublicShopCardsAsync(int? id,int page,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        var rows=(await db.QueryAsync<PublicShopCard>(new CommandDefinition("""
            SELECT s.Id,s.Name,COALESCE(c.Name,'') CategoryName,COALESCE(NULLIF(l.Location,''),NULLIF(trim(concat(a.City,' ',a.Address1,' ',a.Address2)),''),'地址未填写') Address,
                l.Description Introduction,s.Announcement,l.Latitude,l.Longitude,s.IsOpen,NULL::text BusinessHoursMessage,
                CASE WHEN s.ShowPhone THEN s.Phone END Phone,CASE WHEN s.ShowWechat THEN s.WechatId END WeChatId
            FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId AND p.Active AND NOT p.Deleted
            JOIN LATERAL(SELECT app.Status,app.HostingMode,app.Location,app.Description,app.Latitude,app.Longitude FROM dbo.ShopApplication app
                WHERE app.ShopId=s.Id ORDER BY app.CreatedOnUtc DESC,app.Id DESC LIMIT 1) l ON l.Status=2 AND l.HostingMode='platform'
            LEFT JOIN dbo.Address a ON a.Id=s.AddressId LEFT JOIN dbo.ShopCategory c ON c.Id=s.ShopCategoryId
            WHERE NOT s.IsDisabled AND s.DatabaseProvisioningStatus=2 AND (CAST(@id AS int) IS NULL OR s.Id=@id)
            ORDER BY s.Name,s.Id
            """,new{id},cancellationToken:ct))).ToArray();
        var visible=rows.Skip((page-1)*24).Take(24).ToArray();
        var hours=await ReadBusinessHoursAsync(visible.Select(s=>s.Id).ToArray(),ct);
        var now=DateTimeOffset.UtcNow;
        return new(rows.Length,visible.Select(shop=>{
            var status=ShopBusinessClock.Evaluate(shop.Id,shop.IsOpen,false,hours.GetValueOrDefault(shop.Id)??ShopBusinessHours.Default,now);
            return shop with{IsOpen=status.IsOpen,BusinessHoursMessage=status.Message};
        }).ToArray());
    }
    internal async Task<CommunityMapOffice?> ReadPublicCommunityCardAsync(Guid id,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        var document=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT d.document::text FROM community.district d JOIN dbo.person p ON p.personguid::text=d.document->>'captainId'
            WHERE d.Id=@id AND p.Active AND NOT p.Deleted AND COALESCE((d.document->>'active')::boolean,true)
            """,new{id},cancellationToken:ct));
        if(document is null)return null;
        var district=System.Text.Json.JsonSerializer.Deserialize<eShop.Community.CommunityDistrict>(document,new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        return new(id,district.Name,district.CaptainName,district.Office.Address,district.Office.Hours,district.Office.Contact,
            district.Office.Latitude??0,district.Office.Longitude??0,0);
    }
}
