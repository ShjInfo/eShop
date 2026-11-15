namespace eShop.ClientApp.Services.Shops;

public sealed record ManagedShopCategory(int Id, string Name, string Description, int? ParentCategoryId,
    bool Published, bool Deleted, int DisplayOrder, DateTime UpdatedOnUtc)
{
    public string Summary => $"编号 {Id} · {(Deleted ? "已删除" : Published ? "已发布" : "未发布")} · 排序 {DisplayOrder}";
}
public sealed record UpdateShopCategory(string Name, string Description, bool Published, int DisplayOrder, DateTime UpdatedOnUtc);
public interface IShopCategoryManagementService
{
    Task<List<ManagedShopCategory>> GetShopCategoriesAsync(CancellationToken ct);
    Task<ManagedShopCategory> UpdateShopCategoryAsync(int id, UpdateShopCategory request, CancellationToken ct);
}
