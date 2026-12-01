using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public interface ICustomerManagementService
{
    Task<CustomerRoleEditor> GetCustomerRoleEditorAsync(string userId,CancellationToken ct)=>throw new NotSupportedException("角色编辑服务未配置。");
    Task<CustomerRoleEditor> SaveCustomerRolesAsync(string userId,CustomerRolesChange request,CancellationToken ct)=>throw new NotSupportedException("角色编辑服务未配置。");
    Task<PlatformCustomerPage> GetCustomersAsync(int page,int pageSize,CancellationToken ct);
    Task<CustomerStatusResult> ChangeCustomerStatusAsync(string userId,CustomerStatusChange request,CancellationToken ct);
    Task<CustomerPasswordResetResult> ResetCustomerPasswordAsync(string userId,CustomerPasswordResetAuthorization request,CancellationToken ct)
        =>throw new NotSupportedException("密码复位服务未配置。");
}
