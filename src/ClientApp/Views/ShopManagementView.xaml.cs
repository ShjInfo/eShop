namespace eShop.ClientApp.Views;

public partial class ShopManagementView
{
    public ShopManagementView(ShopManagementViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
    }
}
