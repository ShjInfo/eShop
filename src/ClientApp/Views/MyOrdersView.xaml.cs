namespace eShop.ClientApp.Views;

public partial class MyOrdersView
{
    private readonly MyOrdersViewModel _viewModel;

    public MyOrdersView(MyOrdersViewModel viewModel)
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
