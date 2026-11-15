namespace eShop.ClientApp.Views;
public partial class StoreCheckoutView:ContentPageBase
{
    public StoreCheckoutView(StoreCheckoutViewModel viewModel){BindingContext=viewModel;InitializeComponent();}
    private async void OnAddBundleClicked(object sender, EventArgs e)
    {
        if (BindingContext is StoreCheckoutViewModel vm && sender is Button { BindingContext: eShop.StoreCommerce.StoreBundleOption bundle })
            await vm.AddBundleCommand.ExecuteAsync(bundle);
    }
    protected override void OnDisappearing(){(BindingContext as StoreCheckoutViewModel)?.Stop();base.OnDisappearing();}
}
