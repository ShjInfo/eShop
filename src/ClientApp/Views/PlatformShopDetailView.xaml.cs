namespace eShop.ClientApp.Views;

public partial class PlatformShopDetailView : ContentPageBase
{
    public PlatformShopDetailView(PlatformShopDetailViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        AdminNavigationHost.WrapChild(this, "applications", true);
    }
    private async void OnBackClicked(object sender, EventArgs e) => await Shell.Current.GoToAsync("..");
    private async void OnBackupReviewClicked(object sender,EventArgs e)
    {
        if(BindingContext is PlatformShopDetailViewModel {Shop:{Id:>0} shop})
            await Shell.Current.GoToAsync($"ShopBackups?shopId={shop.Id}&review=true");
    }
    private async void OnContactReviewClicked(object sender, EventArgs e)
    {
        if (BindingContext is PlatformShopDetailViewModel { Shop: { Id: > 0 } shop })
            await ShopContactSettingsPage.OpenAsync(this, shop.Id, review: true);
    }
    protected override void OnDisappearing()
    {
        (BindingContext as PlatformShopDetailViewModel)?.Stop();
        base.OnDisappearing();
    }
}
