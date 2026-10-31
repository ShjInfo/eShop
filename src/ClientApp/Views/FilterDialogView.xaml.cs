namespace eShop.ClientApp.Views;

public partial class FilterDialogView : ContentView
{
    public FilterDialogView(CatalogViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
    }
}
