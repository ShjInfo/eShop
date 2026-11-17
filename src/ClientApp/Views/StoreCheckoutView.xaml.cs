namespace eShop.ClientApp.Views;
public partial class StoreCheckoutView:ContentPageBase
{
    private readonly eShop.ClientApp.Services.Shops.ShopRegistrationService _shops;
    public StoreCheckoutView(StoreCheckoutViewModel viewModel,eShop.ClientApp.Services.Shops.ShopRegistrationService shops)
    {
        _shops=shops;
        BindingContext=viewModel;
        InitializeComponent();
    }

    private async void OnManageTasksClicked(object sender,EventArgs e)
    {
        if(BindingContext is StoreCheckoutViewModel {CurrentShop: {CanManage:true} shop})
            await Navigation.PushModalAsync(new TaskCouponManagementPage(_shops,shop.Id));
    }
    private async void OnAddBundleClicked(object sender, EventArgs e)
    {
        if (BindingContext is StoreCheckoutViewModel vm && sender is Button { BindingContext: eShop.StoreCommerce.StoreBundleOption bundle })
            await vm.AddBundleCommand.ExecuteAsync(bundle);
    }
    protected override void OnDisappearing(){(BindingContext as StoreCheckoutViewModel)?.Stop();base.OnDisappearing();}
}
