#nullable enable

namespace eShop.ClientApp.Services.Shops;

public sealed record FeaturedProduct(int Id, string Name, decimal Price, string Currency, string ImageUrl,Guid? ImageKey=null);

public interface IFeaturedProductService
{
    Task<FeaturedProduct[]> GetFeaturedAsync(int shopId, CancellationToken ct);
    Task<byte[]?> GetFeaturedPhotoAsync(int shopId, FeaturedProduct product, CancellationToken ct);
}

public sealed partial class ShopRegistrationService : IFeaturedProductService
{
    public async Task<FeaturedProduct[]> GetFeaturedAsync(int shopId,CancellationToken ct){
        var data=await GetMapDiscoveryAsync(shopId,ct);
        return data.Featured.Where(p=>p.HasImage).Take(6).Select(p=>new FeaturedProduct(p.Id,p.Name,p.Price,data.CurrencyCode,$"api/shops/{shopId}/local-discovery/image/{p.Id}"+(p.ImageKey is {} key?$"/{key:D}":""),p.ImageKey)).ToArray();
    }
    public async Task<byte[]?> GetFeaturedPhotoAsync(int shopId,FeaturedProduct product,CancellationToken ct){
        var path=$"api/shops/{shopId}/local-discovery/image/{product.Id}"+(product.ImageKey is {} key?$"/{key:D}":"");
        if(product.ImageUrl!=path)return null;
        using var request=new HttpRequestMessage(HttpMethod.Get,PublicUrl(path));using var response=await client.SendAsync(request,ct);
        if(!response.IsSuccessStatusCode)return null;
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

}
