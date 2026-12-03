namespace eShop.WebApp.Services.Commerce;
public sealed record WebMallProduct(int ShopId,int ProductId,string Name,decimal Price,string CurrencyCode,bool HasImage)
{
    public eShop.ProductDisplay.ProductDisplayInput? Display { get; init; }
}
public sealed record WebMallPage(WebMallProduct[] Items,int? NextShopId,int? NextProductId,bool Partial=false);
public sealed record MallServiceCardPresentation(string DetailsUrl,string PriceCaption,string Label,string? Availability=null,string? CoverUrl=null,string? ActionLabel=null);
public sealed record WebPublicProductDetail(string ShopName,string CurrencyCode,WebProduct Product){public WebPublicProductPhoto[] Images{get;init;}=[];}
public sealed record WebPublicProductPhoto(Guid ImageKey,bool IsPrimary,int DisplayOrder);
