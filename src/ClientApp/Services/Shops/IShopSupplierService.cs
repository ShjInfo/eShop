using eShop.Suppliers;
namespace eShop.ClientApp.Services.Shops;

public sealed record SupplierDocumentContent(byte[] Data,string ContentType);

public interface IShopSupplierService
{
    async Task<List<SupplierOption>> GetSupplierOptionsAsync(int shopId,CancellationToken ct)
    {
        var result=new List<SupplierOption>();var index=0;
        while(true)
        {
            var page=await GetSuppliersAsync(shopId,"",index++,ct);
            result.AddRange(page.Data.Select(x=>new SupplierOption(x.Id,x.Name)));
            if(page.Data.Count==0||result.Count>=page.Count)break;
        }
        return result;
    }
    Task<SupplierPage> GetSuppliersAsync(int shopId,string search,int page,CancellationToken ct);
    Task<ShopSupplier> GetSupplierAsync(int shopId,long id,CancellationToken ct);
    Task<ShopSupplier> SaveSupplierAsync(int shopId,long? id,SaveSupplier request,CancellationToken ct);
    Task DeleteSupplierAsync(int shopId,long id,long revision,CancellationToken ct)=>throw new NotSupportedException();
    Task<SupplierDocumentUpdate> UploadSupplierDocumentAsync(int shopId,long id,string kind,long revision,string fileName,byte[] bytes,CancellationToken ct);
    Task<SupplierDocumentContent> GetSupplierDocumentAsync(int shopId,long id,string kind,CancellationToken ct);
}
