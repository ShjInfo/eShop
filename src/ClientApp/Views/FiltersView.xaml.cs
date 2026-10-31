namespace eShop.ClientApp.Views;

public partial class FiltersView : ContentPageBase
{
    private readonly CatalogViewModel _viewModel;

    public FiltersView(CatalogViewModel viewModel)
    {
        BindingContext = _viewModel = viewModel;

        InitializeComponent();
    }

    private async void ApplyClicked(object sender, EventArgs e)
    {
        if (_viewModel.ApplyFilterCommand.CanExecute(null))
        {
            await _viewModel.ApplyFilterCommand.ExecuteAsync(null);
        }

        await Shell.Current.GoToAsync("..");
    }

    private async void ClearClicked(object sender, EventArgs e)
    {
        if (_viewModel.ClearFilterCommand.CanExecute(null))
        {
            await _viewModel.ClearFilterCommand.ExecuteAsync(null);
        }

        await Shell.Current.GoToAsync("..");
    }
}
