namespace eShop.ClientApp.Services.Shops;

public sealed record CustomerRoleSummary(string Id,string Name,string NormalizedName,int MemberCount);
public interface ICustomerRoleService
{
    Task<List<CustomerRoleSummary>> GetCustomerRolesAsync(CancellationToken ct);
}
