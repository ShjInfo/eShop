namespace eShop.ClientApp.Views;

public partial class OrderDetailView
{
    public OrderDetailView(OrderDetailViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        TaskPageNavigation.Attach(this, "返回订单", title:"订单详情");
    }
}
