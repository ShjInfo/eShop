using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Pos;

public interface IPosMemberCheckoutService
{
    Task<List<ShopDirectoryEntry>> ShopsAsync(CancellationToken ct);
    Task<PlatformMemberState> PlatformMemberAsync(bool issue,CancellationToken ct)=>Task.FromResult(new PlatformMemberState("",DateTimeOffset.UtcNow,[]));
    Task<ShopMemberConsumptionPlan> ConsumptionPlanAsync(int shop,CancellationToken ct)=>Task.FromResult(new ShopMemberConsumptionPlan(shop,false,"","",0));
    Task<CustomerConsumptionPage> ConsumptionHistoryAsync(int shop,int page,CancellationToken ct)=>Task.FromResult(new CustomerConsumptionPage(shop,"",page,20,0,[]));
    Task<PosMemberIdentity> MemberAsync(int shop,CancellationToken ct);
    Task<PosCustomerCheckout[]> CheckoutsAsync(int shop,CancellationToken ct);
    Task<PosCustomerCheckout> DecideAsync(int shop,Guid key,bool confirm,CancellationToken ct);
    Task<PosCustomerCheckout> ReportAsync(int shop,Guid key,PosCheckoutPaymentReport report,CancellationToken ct);
}

public sealed class PosMemberCheckoutService(ShopRegistrationService service):IPosMemberCheckoutService
{
    public Task<ShopMemberConsumptionPlan> ConsumptionPlanAsync(int shop,CancellationToken ct)=>service.GetMemberConsumptionPlanAsync(shop,ct);
    public Task<CustomerConsumptionPage> ConsumptionHistoryAsync(int shop,int page,CancellationToken ct)=>service.GetCustomerConsumptionHistoryAsync(shop,page,ct);
    public Task<PlatformMemberState> PlatformMemberAsync(bool issue,CancellationToken ct)=>service.GetPlatformMemberStateAsync(issue,ct);
    public Task<List<ShopDirectoryEntry>> ShopsAsync(CancellationToken ct)=>service.GetStoreDirectoryAsync(false,ct);
    public Task<PosMemberIdentity> MemberAsync(int shop,CancellationToken ct)=>service.GetPosMemberCodeAsync(shop,ct);
    public Task<PosCustomerCheckout[]> CheckoutsAsync(int shop,CancellationToken ct)=>service.GetPosCustomerCheckoutsAsync(shop,ct);
    public Task<PosCustomerCheckout> DecideAsync(int shop,Guid key,bool confirm,CancellationToken ct)=>service.DecidePosCustomerCheckoutAsync(shop,key,confirm,ct);
    public Task<PosCustomerCheckout> ReportAsync(int shop,Guid key,PosCheckoutPaymentReport report,CancellationToken ct)=>service.ReportPosCustomerPaymentAsync(shop,key,report,ct);
}
