namespace eShop.ClientApp.Views;

public partial class ProductManagementView
{
    private readonly ProductManagementViewModel _viewModel;

    public ProductManagementView(ProductManagementViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        if (_viewModel.IsInitialized)
        {
            _viewModel.RefreshCommand.Execute(null);
        }
    }
}
