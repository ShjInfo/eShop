namespace eShop.ClientApp.Views;

// The second step is a normal shop page; the initial preview remains modal.
public sealed class ShopCatalogItemView : CatalogItemView
{
    public ShopCatalogItemView(CatalogItemViewModel viewModel) : base(viewModel)
    {
        Shell.SetPresentationMode(this, PresentationMode.NotAnimated);
        Shell.SetNavBarIsVisible(this,false);
        Shell.SetTabBarIsVisible(this,false);
        Shell.SetBackButtonBehavior(this, new BackButtonBehavior { IsVisible = false, IsEnabled = false });
        Padding = 0;
        BackgroundColor = Colors.White;
    }
}
