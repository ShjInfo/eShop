namespace eShop.ClientApp.Views;

public partial class MapView
{
    private async void OnRadiusSelected(object? sender, EventArgs args)
    {
        if (sender is Picker { SelectedItem: int meters })
            await _viewModel.SetRadiusCommand.ExecuteAsync(meters);
    }
}
