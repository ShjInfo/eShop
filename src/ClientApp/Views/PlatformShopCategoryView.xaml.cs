namespace eShop.ClientApp.Views;

public partial class PlatformShopCategoryView : ContentPageBase
{
    public PlatformShopCategoryView(PlatformShopCategoryViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        AdminNavigationHost.WrapChild(this, "shop-categories");
    }

    protected override void OnDisappearing()
    {
        (BindingContext as PlatformShopCategoryViewModel)?.Stop();
        base.OnDisappearing();
    }
}
