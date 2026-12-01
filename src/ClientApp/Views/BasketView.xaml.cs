namespace eShop.ClientApp.Views;

public partial class BasketView
{
    public BasketView(BasketViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        TaskPageNavigation.Attach(this, title:"购物车");
    }
}
