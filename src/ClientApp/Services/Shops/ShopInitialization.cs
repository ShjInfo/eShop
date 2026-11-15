using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public static class ShopInitialization
{
    public const string DeferredMessage="店铺装修包尚未初始化。这是开店的必需步骤，可在店铺列表状态栏点击“待初始化”继续执行。";
    public static async Task<PlatformShopSummary> ConfirmAndStartAsync(int shopId,string name,
        IShopRegistrationService service,IDialogService dialogs,CancellationToken ct)
    {
        var confirmed=await dialogs.ShowConfirmationAsync(
            $"是否立即为“{name}”执行初始化店铺装修包？\n\n这将创建店铺数据库和基础数据，是开店的必需步骤。选择“否”可稍后在店铺列表状态栏继续。",
            "初始化店铺装修包","是，立即执行","否，稍后执行");
        ct.ThrowIfCancellationRequested();
        if(!confirmed)return null;
        // Recheck after confirmation, because another administrator may have started or finished the task.
        var current=await service.GetShopAsync(shopId,ct);
        if(current.DatabaseProvisioningStatus is not (0 or 3))return current;
        var started=await service.ProvisionAsync(shopId,ct);
        var updated=await service.GetShopAsync(shopId,ct);
        // The script can take a moment to publish its running status.
        return started.Started&&updated.DatabaseProvisioningStatus==0
            ?updated with{DatabaseProvisioningStatus=1}:updated;
    }
}
