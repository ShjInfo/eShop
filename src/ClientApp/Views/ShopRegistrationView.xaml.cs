namespace eShop.ClientApp.Views;

public partial class ShopRegistrationView : ContentPageBase
{
    public ShopRegistrationView(ShopRegistrationViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        AdminNavigationHost.WrapChild(this, "registration");
    }

    protected override void OnDisappearing()
    {
        (BindingContext as ShopRegistrationViewModel)?.Stop();
        base.OnDisappearing();
    }
}
