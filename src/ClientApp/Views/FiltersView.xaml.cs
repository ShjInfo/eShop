namespace eShop.ClientApp.Views;

public partial class FiltersView : ContentPageBase
{
    private readonly CatalogViewModel _viewModel;

    public FiltersView(CatalogViewModel viewModel)
    {
        BindingContext = _viewModel = viewModel;

        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        BrandPicker.SelectedItem = _viewModel.Brands.FirstOrDefault(x => x.Value?.Id == _viewModel.SelectedBrand?.Id);
        TypePicker.SelectedItem = _viewModel.Types.FirstOrDefault(x => x.Value?.Id == _viewModel.SelectedType?.Id);
    }

    private async void CancelClicked(object sender, EventArgs e)
    {
        _viewModel.IsFiltering = false;
        await Shell.Current.GoToAsync("..");
    }

    private async void ApplyClicked(object sender, EventArgs e)
    {
        if (BrandPicker.SelectedItem is CatalogBrandSelectionViewModel brand) _viewModel.SetBrandSelection(brand, true);
        else { _viewModel.SelectedBrand = null; foreach (var item in _viewModel.Brands) item.Selected = false; }
        if (TypePicker.SelectedItem is CatalogTypeSelectionViewModel type) _viewModel.SetTypeSelection(type, true);
        else { _viewModel.SelectedType = null; foreach (var item in _viewModel.Types) item.Selected = false; }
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
