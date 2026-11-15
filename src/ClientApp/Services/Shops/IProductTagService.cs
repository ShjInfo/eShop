namespace eShop.ClientApp.Services.Shops;

public sealed record ProductTagRow(int Id,string Name);
public sealed record ProductTagPage(List<ProductTagRow> Items,int TotalCount,int Page,int PageSize);
public interface IProductTagService
{
    Task<ProductTagPage> GetProductTagsAsync(string search,int page,int pageSize,CancellationToken ct);
}
