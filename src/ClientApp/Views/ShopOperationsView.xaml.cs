namespace eShop.ClientApp.Views;

public partial class ShopOperationsView : ContentPageBase, IQueryAttributable
{
    private readonly ShopOperationsViewModel _viewModel;
    private AdminNavigationHost _navigationHost;

    public ShopOperationsView(ShopOperationsViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        _viewModel.ApplyQueryAttributes(query);
        Title = _viewModel.Section switch
        {
            "shop-orders" => "订单列表",
            "shop-returns" => "退货列表",
            _ => "进销存"
        };
        if (_navigationHost is null)
        {
            AdminNavigationHost.WrapChild(this, _viewModel.Section);
            _navigationHost = (AdminNavigationHost)Content;
        }
        else
            _navigationHost.UpdateCurrentSection(_viewModel.Section);
    }

    private void OnClearWarehouse(object sender, EventArgs e) => _viewModel.Warehouse = null;

    protected override void OnDisappearing()
    {
        _viewModel.Stop();
        base.OnDisappearing();
    }
}
