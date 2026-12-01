using eShop.Shop.API;

namespace eShop.ClientApp.ViewModels;

public partial class PosMemberCheckoutViewModel
{
    private bool _reviewReceiptBeforePayment=true;
    private readonly HashSet<(int Shop,Guid Key)> _directCheckoutAttempts=[];
    public bool ReviewReceiptBeforePayment
    {
        get=>_reviewReceiptBeforePayment;
        private set
        {
            if(SetProperty(ref _reviewReceiptBeforePayment,value))OnPropertyChanged(nameof(CheckoutPreferenceSummary));
        }
    }
    public string CheckoutPreferenceSummary=>ReviewReceiptBeforePayment?"先查看购物小票，再进入付款。":"跳过小票确认，直接进入付款；不会自动扣款。";

    public Task SetReviewReceiptBeforePaymentAsync(bool review)=>RunAsync(async ct=>
    {
        if(!customers.IsCurrent(_scope))return;
        preferences?.SetReviewReceipt(_scope,review);
        ReviewReceiptBeforePayment=review;
        if(SelectedShop is { } shop)await ApplyCheckoutPreferenceAsync(shop.Id,_version,ct);
    });

    private async Task ApplyCheckoutPreferenceAsync(int shop,long version,CancellationToken ct)
    {
        if(ReviewReceiptBeforePayment||!HasMember||!HasKnownShop||!Current(shop,version))return;
        var active=Checkouts.Where(x=>x.ShopId==shop&&x.ExpiresOnUtc>DateTime.UtcNow&&
            x.State is "PendingCustomer" or "CustomerConfirmed" or "CustomerReportedPaid").ToArray();
        if(active.Length!=1)
        {
            if(active.Length>1)Message="收到多笔待付款清单，请先核对本次购物小票。";
            return;
        }
        var checkout=active[0];
        if(checkout.State!="PendingCustomer"||!_directCheckoutAttempts.Add((shop,checkout.CheckoutKey)))return;
        try
        {
            // Confirm only this immutable backend snapshot. No payment report, charge or posting is performed here.
            var result=await api.DecideAsync(shop,checkout.CheckoutKey,true,ct);
            if(!Current(shop,version))return;
            if(result.ShopId!=shop||result.CheckoutKey!=checkout.CheckoutKey)throw new InvalidOperationException("付款清单归属不匹配。");
            var index=Checkouts.IndexOf(checkout);
            if(index>=0)Checkouts[index]=result;
            Message=result.State=="CustomerConfirmed"?"已按您的设置进入付款。请核对店名和金额，支付仍由您确认。":"清单状态已变化，请核对后继续。";
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception)
        {
            if(Current(shop,version))Message="未能进入付款，请手动核对小票后继续；不会自动重复提交。";
        }
    }
}
