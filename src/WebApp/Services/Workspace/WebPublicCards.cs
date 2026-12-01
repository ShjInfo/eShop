using System.Net;
using System.Text.Json;
using System.Xml.Linq;

namespace eShop.WebApp.Services.Workspace;

public sealed record WebPublicShopCard(int Id,string Name,string CategoryName,string Address,string? Introduction,string? Announcement,
    double? Latitude,double? Longitude,bool IsOpen,string? BusinessHoursMessage,string? Phone,string? WeChatId)
{
    public string TemplateId {get;init;}="plain-white";
    public DateTimeOffset? ThemeRefreshAt {get;init;}
    public Guid? LogoDesignId {get;init;}
    public Guid? LeafletDesignId {get;init;}
}
public sealed record WebPublicShopPage(int Total,WebPublicShopCard[] Items);
public static class WebPublicCards
{
    public static async Task<T?> ReadAsync<T>(IHttpClientFactory clients,string path,CancellationToken ct=default)
    {
        using var reply=await clients.CreateClient("WebPlatform").GetAsync(path,ct);
        if(reply.StatusCode==HttpStatusCode.NotFound)return default;
        if(!reply.IsSuccessStatusCode)throw new WebWorkspaceException(reply.StatusCode,"公开服务资料暂时无法读取，请稍后重试。");
        return await reply.Content.ReadFromJsonAsync<T>(ct);
    }
    public static string Url(IConfiguration configuration,string baseUri,string path)
    {
        var configured=configuration["PublicSite:BaseUrl"];
        var origin=Uri.TryCreate(configured,UriKind.Absolute,out var uri)&&uri.Scheme is "https" or "http"?uri:new Uri(baseUri);
        return new Uri(origin,path).AbsoluteUri;
    }
    public static string ShopJson(WebPublicShopCard card,string url)
    {
        var json=new Dictionary<string,object?>{{"@context","https://schema.org"},{"@type","LocalBusiness"},{"name",card.Name},{"url",url},
            {"address",new Dictionary<string,string>{{"@type","PostalAddress"},{"streetAddress",card.Address}}}};
        if(!string.IsNullOrWhiteSpace(card.Introduction))json["description"]=card.Introduction;
        if(!string.IsNullOrWhiteSpace(card.Phone))json["telephone"]=card.Phone;
        if(card.Latitude is {} lat&&card.Longitude is {} lng&&double.IsFinite(lat)&&double.IsFinite(lng)&&Math.Abs(lat)<=90&&Math.Abs(lng)<=180&&(lat!=0||lng!=0))
            json["geo"]=new Dictionary<string,object>{{"@type","GeoCoordinates"},{"latitude",lat},{"longitude",lng}};
        return JsonSerializer.Serialize(json);
    }
    public static void MapPublicCardDiscovery(this WebApplication app)
    {
        app.MapGet("/robots.txt",(HttpContext http,IConfiguration config)=>Results.Text("User-agent: *\nAllow: /discover\nAllow: /shops/\nAllow: /community/\nDisallow: /invite/\nDisallow: /api/public/contact-invites/\nDisallow: /messages\nDisallow: /operations\nDisallow: /maintenance\nDisallow: /profile\nDisallow: /cart\nDisallow: /checkout\nDisallow: /context\nSitemap: "+Url(config,http.Request.Scheme+"://"+http.Request.Host+"/","/sitemap.xml")+"\n","text/plain; charset=utf-8")).AllowAnonymous();
        app.MapGet("/sitemap.xml",async(HttpContext http,IHttpClientFactory clients,IConfiguration config)=>
        {
            var page=await ReadAsync<WebPublicShopPage>(clients,"api/public/cards/shops?page=1",http.RequestAborted);
            XNamespace ns="http://www.sitemaps.org/schemas/sitemap/0.9";
            var total=Math.Max(1,(int)Math.Ceiling((page?.Total??0)/24d));
            var origin=http.Request.Scheme+"://"+http.Request.Host+"/";
            var xml=new XDocument(new XElement(ns+"urlset",Enumerable.Range(1,Math.Min(50000,total)).Select(index=>new XElement(ns+"url",new XElement(ns+"loc",Url(config,origin,index==1?"/discover":"/discover?page="+index))))));
            return Results.Text(xml.ToString(),"application/xml; charset=utf-8");
        }).AllowAnonymous();
    }
}
