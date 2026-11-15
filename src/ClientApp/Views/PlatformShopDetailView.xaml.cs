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
    protected override void OnDisappearing()
    {
        (BindingContext as PlatformShopDetailViewModel)?.Stop();
        base.OnDisappearing();
    }
}
