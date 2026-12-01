using System.Globalization;

namespace eShop.WebApp.Services.Commerce;

public sealed record WebMapPromotionSettings(bool Enabled,int ProductId,string Title,string Description,DateTimeOffset StartsAt,DateTimeOffset EndsAt,long Revision=0,
    int DisplayDays=3,int IntervalDays=15,DateTimeOffset? NextStartAfter=null,bool Suppressed=false,string? SupervisionReason=null)
{
    public static WebMapPromotionSettings FromForm(IFormCollection form,long revision)
    {
        if(!int.TryParse(form["ProductId"],out var product))product=0;
        DateTimeOffset ReadTime(string field)
        {
            if(!DateTime.TryParseExact(form[field],"yyyy-MM-ddTHH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                throw new ArgumentException("请选择完整的开始和结束日期时间。");
            return new DateTimeOffset(DateTime.SpecifyKind(time,DateTimeKind.Unspecified),TimeSpan.FromHours(8));
        }
        var starts=ReadTime("StartsAt");
        return new(form["Enabled"]=="true",product,form["Title"].ToString(),form["Description"].ToString(),starts,starts.AddDays(3),revision);
    }
}
public sealed record WebMapPromotionProduct(int ProductId,string ProductName,DateTimeOffset StartsAt,DateTimeOffset EndsAt,bool HasImage);
public sealed record WebCommunityMapPolicy(int DisplayDays=3,int IntervalDays=15);
public sealed record WebCommunityMapActor(Guid Id,string Name,bool Admin);
public sealed record WebCommunityOffice(string Address="",string Hours="",string Contact="",double? Latitude=null,double? Longitude=null);
public sealed record WebCommunityMapDistrict(Guid Id,string Name,bool Active,Guid? CaptainId,long Version,WebCommunityMapPolicy MapPromotionPolicy,int[] Shops,WebCommunityOffice? Office=null,eShop.ShopCards.CommunityCardTheme? CardTheme=null);
public sealed record WebCommunityMapSnapshot(WebCommunityMapActor Actor,WebCommunityMapDistrict[] Districts);
public sealed record WebCommunityPromotionReview(Guid DistrictId,int ShopId,string ShopName,bool Enabled,int ProductId,string Title,string Description,
    DateTimeOffset? StartsAt,DateTimeOffset? EndsAt,bool Suppressed,string? Reason,bool Configured=true);
public sealed record WebSupervisionOffer(int ProductId,string ProductName,DateTimeOffset StartsAt,DateTimeOffset EndsAt,bool HasImage,bool IsPercentage,decimal Discount);
public sealed record WebCommunityShopActivities(int ShopId,string CurrencyCode,WebSupervisionOffer[] Offers,eShop.WebApp.Services.Workspace.WebLocalDiscoveryProduct[] Lotteries);
