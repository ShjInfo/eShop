namespace eShop.ShopDesign;

public sealed record ShopDesignConfig(bool Available,string Message,string Provider,string Model,string PriceVersion,decimal? EstimatedPerImage,string Currency,string RulesVersion,string RulesHash);
public sealed record ShopDesignRequest(Guid RequestId,string Kind,int ProductId,string Brief,bool Consent);
public sealed record ShopDesignDraft(Guid Id,string Kind,int ProductId,string Brief,string State,string? Message,DateTimeOffset CreatedAt,string Model,string PriceVersion,decimal? EstimatedCost,decimal? ActualCost,int? ImageCount,string RulesVersion,string RulesHash);
public sealed record ShopDesignTarget(string Kind,int ProductId,Guid Revision,Guid? ImageId);
public sealed record ShopDesignSnapshot(string ShopName,string Currency,int ProductId,Guid ProductKey,string? ProductName,string? Description,decimal? Price,bool? Published,string? OfferJson);
public sealed record ShopDesignPublish(Guid Revision,Guid? ImageId,bool Confirmed=false,ShopDesignSnapshot? Snapshot=null);
public sealed record ShopDesignProduct(int Id,string Name,bool Published);
public sealed record ShopDesignPublication(Guid Id,string Kind,int ProductId,DateTime CreatedAt);
public sealed record ShopDesignImage(byte[] Bytes,string MimeType);
public static class ShopDesignKinds
{
    public static bool Valid(string? kind)=>kind is "product" or "logo" or "promotion" or "leaflet";
    public static string Name(string kind)=>kind switch{"product"=>"商品图片","logo"=>"店铺 Logo","promotion"=>"促销海报","leaflet"=>"宣传页",_=>"设计"};
}
