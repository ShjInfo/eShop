using eShop.ClientApp.Services.Identity;
namespace eShop.ClientApp.Services.Shops;

// A single account-scoped watcher feeds the existing unified header badge across all pages.
public sealed class ChatRealtime(ShopRegistrationService service,CustomerContext customers)
{
    private CustomerContext.Scope scope;
    private CancellationTokenSource lifetime;
    private bool subscribed;
    public void Observe()
    {
        if(!subscribed){subscribed=true;customers.Changed+=Observe;}
        var next=customers.Current.Scope;if(next==scope)return;
        lifetime?.Cancel();scope=next;lifetime=new();
        if(next.IsAuthenticated)_=RunAsync(next,lifetime.Token);
    }
    private async Task RunAsync(CustomerContext.Scope expected,CancellationToken ct)
    {
        try{
            await service.WatchChatsAsync(async()=>{
                if(!customers.IsCurrent(expected)){ct.ThrowIfCancellationRequested();return;}
                var unread=await service.GetUnreadMessageCountAsync(ct);
                await MainThread.InvokeOnMainThreadAsync(()=>customers.TrySetUnreadCount(expected,unread.Count));
            },_=>{},ct);
        }catch(OperationCanceledException){}catch(Exception e)when(e is InvalidOperationException or HttpRequestException or IOException){}
    }
}
