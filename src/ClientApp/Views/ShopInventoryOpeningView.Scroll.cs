namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private async Task ScrollToMeasuredContentAsync(View target,CancellationToken ct)
    {
        if(target.Height<=0)
        {
            var measured=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnMeasured(object sender,EventArgs args){if(target.Height>0)measured.TrySetResult();}
            target.SizeChanged+=OnMeasured;
            try{await measured.Task.WaitAsync(ct);}finally{target.SizeChanged-=OnMeasured;}
        }
        ct.ThrowIfCancellationRequested();
        await target.Dispatcher.DispatchAsync(()=>ScrollToPageContentAsync(target));
    }
}
