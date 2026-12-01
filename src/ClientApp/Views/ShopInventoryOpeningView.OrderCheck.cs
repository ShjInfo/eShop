using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private long? _unreviewedOpeningOrders;
    private string OpeningOrderCheckStatus=>_unreviewedOpeningOrders is null?"未通过 · 订单状态尚未读取"
        :_unreviewedOpeningOrders>0?$"未通过 · {_unreviewedOpeningOrders} 单未核对"
        :_draft.Finance?.OrdersConfirmed==true?"已通过":"待确认 · 无未核对订单";

    private async Task RefreshOpeningOrderCheckAsync(CancellationToken ct)
    {
        _preview=null;_wizardAck=false;
        _unreviewedOpeningOrders=null;
        long pending=0;
        try
        {
            // Count all pages, rather than allowing the first visible page to stand for all orders.
            for(var page=0;;page++)
            {
                var result=await Get<ShopOpeningOrderPage>($"/inventory/opening/orders?pageIndex={page}&pageSize=100",ct);
                ct.ThrowIfCancellationRequested();
                pending+=result.Data.Count(order=>order.Decision is not ("Reserve" or "Ignore" or "AlreadyShipped")||string.IsNullOrWhiteSpace(order.Reason));
                if((page+1L)*result.PageSize>=result.Count)break;
                if(result.Data.Count==0||result.PageSize<=0)return;
            }
            _unreviewedOpeningOrders=pending;
        }
        catch(ShopOperationsRequestException){Message("订单核对状态暂时无法读取，请在第三步刷新重试。");}
    }
    private async Task<bool> CheckOpeningOrdersAsync(CancellationToken ct)
    {
        CaptureDraft();await RefreshOpeningOrderCheckAsync(ct);
        if(_unreviewedOpeningOrders==0&&_draft.Finance?.OrdersConfirmed==true)return true;
        _step=2;_preview=null;_wizardAck=false;RenderWizard();
        Message("第三步尚未通过：请逐单保存核对结果，并确认已有订单及款项均已核对。");
        await ScrollToPageStartAsync();return false;
    }
}
