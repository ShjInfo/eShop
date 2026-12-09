using System.Text.Json;
using Dapper;
using eShop.Shop.API;

namespace eShop.Shop.API;

public sealed record LocalDiscoveryProduct(int Id,string Name,decimal Price,string CategoryName,bool DailyDeal,bool Lottery,bool NewOrSpecial,
    string? LotteryTerms,string? OfferDescription,bool HasImage,Guid? ImageKey=null);
public sealed record LocalShopDiscovery(LocalDiscoveryProduct[] Items,string CurrencyCode){public LocalDiscoveryProduct[] Featured{get;init;}=[];}
public sealed partial class ShopCatalogRepository
{
    private sealed record DiscoveryRow(int Id,string Name,decimal Price,string CategoryName,string Tags,DateTime CreatedOnUtc,string? VariantJson,bool HasImage);
    public async Task<LocalShopDiscovery> ReadLocalDiscoveryAsync(CancellationToken ct)
    {
        await using var db=await OpenConnectionAsync(ct);
        var rows=await db.QueryAsync<DiscoveryRow>(new CommandDefinition("""
            SELECT p.Id::int Id,p.Name,p.Price,COALESCE(p.CatalogTypeName,'') CategoryName,COALESCE(array_to_string(p.Tags,' '),'') Tags,
                p.CreatedOnUtc,p.VariantConfiguration::text VariantJson,
                EXISTS(SELECT 1 FROM dbo.ImageAsset i WHERE i.OwnerType='Product' AND i.OwnerKey=p.ProductKey AND i.MimeType IN ('image/png','image/jpeg','image/webp')) HasImage
            FROM dbo.Product p WHERE p.Published AND NOT p.Deleted ORDER BY p.CreatedOnUtc DESC,p.Id DESC LIMIT 200
            """,cancellationToken:ct));
        var now=DateTimeOffset.UtcNow;var result=new List<LocalDiscoveryProduct>();
        foreach(var row in rows)
        {
            ShopVariantConfiguration? variants;
            try{variants=row.VariantJson is null?null:JsonSerializer.Deserialize<ShopVariantConfiguration>(row.VariantJson);}
            catch(JsonException){continue;}
            var offer=variants?.Offer;var active=MapOfferActive(offer,now);
            var words=row.CategoryName+" "+row.Tags;
            var daily=active&&new[]{"日用","百货","清洁","家居","纸品","洗护","生活用品"}.Any(words.Contains);
            var lottery=variants?.HasPurchaseLottery==true&&!string.IsNullOrWhiteSpace(variants.LotteryTerms);
            var special=row.CreatedOnUtc>=now.UtcDateTime.AddDays(-30)||new[]{"特色","特产","新奇","新品","限量"}.Any(words.Contains);
            if(!daily&&!lottery&&!special)continue;
            result.Add(new(row.Id,row.Name,row.Price,row.CategoryName,daily,lottery,special,lottery?variants!.LotteryTerms:null,
                active?(offer!.IsPercentage?$"标价基础上优惠{offer.Discount:0.##}%":"活动直降，适用规格及金额以商品结算为准"):null,row.HasImage));
        }
        var currency=await db.ExecuteScalarAsync<string>(new CommandDefinition("SELECT DefaultCurrencyCode FROM dbo.ShopInstance WHERE Id=1",cancellationToken:ct));
        var storefront=await ReadStorefrontAsync(false,ct);
        var featured=new List<LocalDiscoveryProduct>();
        foreach(var item in storefront.Slides.Take(6))
            if((item.ImageKey is {} key?await GetGalleryImageAsync(item.Id,key,ct,false):await GetImageAsync(item.Id,ct)) is not null)featured.Add(new(item.Id,item.Name,item.Price,"",false,false,true,null,null,true,item.ImageKey));
        return new(result.ToArray(),currency??""){Featured=featured.ToArray()};
    }
    public async Task<string[]> ReadMatchingPublicProductNamesAsync(string keyword,CancellationToken ct)
    {
        await using var db=await OpenConnectionAsync(ct);
        return(await db.QueryAsync<string>(new CommandDefinition("""
            SELECT p.Name FROM dbo.Product p WHERE p.Published AND NOT p.Deleted AND
                (strpos(lower(concat(p.Name,' ',p.CatalogTypeName,' ',array_to_string(p.Tags,' '),' ',p.VariantConfiguration->>'LotteryTerms')),lower(@keyword))>0
                OR (@keyword='抽奖' AND p.VariantConfiguration->>'HasPurchaseLottery'='true'))
            ORDER BY p.Name,p.Id LIMIT 3
            """,new{keyword},cancellationToken:ct))).ToArray();
    }
}
