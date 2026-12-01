using System.Text.Json;
using Dapper;
using eShop.ProductDisplay;

namespace eShop.Shop.API;
public sealed record PublicShopNavigation(string[] Categories,string[] Brands);
public sealed record PublicMallCatalogProduct(int Id,string Name,decimal Price,bool HasImage)
{
    public ProductDisplayInput? Display { get; init; }
}
public sealed partial class ShopCatalogRepository
{
    public async Task<PublicShopNavigation> PublicShopNavigationAsync(CancellationToken ct)
    {
        await using var db=await OpenConnectionAsync(ct);
        using var rows=await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT DISTINCT btrim(CatalogTypeName) FROM dbo.Product WHERE Published AND NOT Deleted AND btrim(CatalogTypeName)<>'' ORDER BY 1;
            SELECT DISTINCT btrim(CatalogBrandName) FROM dbo.Product WHERE Published AND NOT Deleted AND btrim(CatalogBrandName)<>'' ORDER BY 1;
            """,cancellationToken:ct));
        return new((await rows.ReadAsync<string>()).ToArray(),(await rows.ReadAsync<string>()).ToArray());
    }
    private sealed record MallDisplayRow(int Id,string Name,decimal Price,string? VariantJson,decimal? AverageRating,bool HasBundle,bool HasImage);
    public async Task<PublicMallCatalogProduct[]> PublicMallProductsAsync(int afterProduct,int count,string? search,CancellationToken ct,int selectedProduct=0,string? category=null)
    {
        await using var db=await OpenConnectionAsync(ct);
        var rows=await db.QueryAsync<MallDisplayRow>(new CommandDefinition("""
            SELECT p.Id::int Id,p.Name,p.Price,
                p.VariantConfiguration::text VariantJson,
                (SELECT AVG(r.Rating) FROM dbo.HostedProductReview r WHERE r.ProductId=p.Id AND r.Rating BETWEEN 0 AND 5) AverageRating,
                EXISTS(SELECT 1 FROM dbo.ShopBundleLine l WHERE l.ProductId=p.Id
                    AND NOT EXISTS(SELECT 1 FROM dbo.ShopBundleLine other JOIN dbo.Product component ON component.Id=other.ProductId
                        WHERE other.BundleId=l.BundleId AND (NOT component.Published OR component.Deleted))) HasBundle,
                EXISTS(SELECT 1 FROM dbo.ImageAsset i WHERE i.OwnerType='Product' AND i.OwnerKey=p.ProductKey
                    AND i.MimeType IN ('image/png','image/jpeg','image/webp')) HasImage
            FROM dbo.Product p WHERE p.Published AND NOT p.Deleted AND p.Id>@afterProduct AND (@selectedProduct=0 OR p.Id=@selectedProduct)
                AND (@category='' OR p.CatalogTypeName=@category)
                AND (@search='' OR strpos(lower(concat(p.Name,' ',p.CatalogTypeName,' ',array_to_string(p.Tags,' '))),lower(@search))>0)
            ORDER BY p.Id LIMIT @count
            """,new{afterProduct,selectedProduct,category=category?.Trim()??"",count=Math.Clamp(count,1,25),search=search?.Trim()??""},cancellationToken:ct));
        return rows.Select(row=>{
            ShopVariantConfiguration? variants=null;
            try{if(row.VariantJson is not null)variants=JsonSerializer.Deserialize<ShopVariantConfiguration>(row.VariantJson);}
            catch(JsonException){ /* A malformed optional promotion must not advertise an offer. */ }
            return new PublicMallCatalogProduct(row.Id,row.Name,row.Price,row.HasImage){Display=new(row.Price,
                variants?.Offer is {} offer?new(offer.IsPercentage,offer.Discount,offer.StartsAt,offer.EndsAt):null,
                variants?.QuantityPrices?.Select(t=>new DisplayTier(t.MinimumQuantity,t.UnitPrice)).ToArray(),
                variants?.Values?.Any(v=>v.PriceAdjustment!=0)==true||variants?.Combinations?.Any(v=>v.PriceAdjustment!=0)==true,
                variants?.AllowsCoupons==true,row.HasBundle,variants?.TrialMode??"None",variants?.HasPurchaseLottery==true,
                row.AverageRating,variants?.AllowsRatings!=false,variants?.TrialTerms,variants?.LotteryTerms)};
        }).ToArray();
    }
}
