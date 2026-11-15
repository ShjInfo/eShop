namespace eShop.ClientApp.Views;

public partial class PlatformShopListView : ContentPageBase
{
    public PlatformShopListView(PlatformShopListViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        AdminNavigationHost.WrapChild(this, "applications");
    }
    private async void OnDetailsClicked(object sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: Models.Shops.ManagedShop shop } && BindingContext is PlatformShopListViewModel vm)
            await vm.OpenDetailsCommand.ExecuteAsync(shop);
    }
    private async void OnInitializeClicked(object sender,EventArgs e)
    {
        if(sender is Button {CommandParameter:Models.Shops.ManagedShop shop}&&BindingContext is PlatformShopListViewModel vm)
            await vm.InitializeShopCommand.ExecuteAsync(shop);
    }
    private async void OnPrimaryActionClicked(object sender,EventArgs e)
    {
        if(sender is Button {CommandParameter:Models.Shops.ManagedShop shop}&&BindingContext is PlatformShopListViewModel vm)
            await vm.PrimaryActionCommand.ExecuteAsync(shop);
    }
    protected override void OnDisappearing()
    {
        (BindingContext as PlatformShopListViewModel)?.Stop();
        base.OnDisappearing();
    }
}
