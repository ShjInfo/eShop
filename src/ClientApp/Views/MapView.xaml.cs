using Microsoft.Maui.Controls.Maps;
using Microsoft.Maui.Maps;
using Map = Microsoft.Maui.Controls.Maps.Map;

namespace eShop.ClientApp.Views;

#nullable enable

public partial class MapView
{
    public MapView(MapViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (BindingContext is MapViewModel viewModel)
        {
            viewModel.PropertyChanged += ViewModel_PropertyChanged;
            MoveToView(viewModel);
        }
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (BindingContext is MapViewModel viewModel)
        {
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        }
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if ((e.PropertyName == nameof(MapViewModel.MapCenter) || e.PropertyName == nameof(MapViewModel.Stores)) &&
            BindingContext is MapViewModel viewModel)
        {
            MoveToView(viewModel);
        }
    }

    private void MoveToView(MapViewModel viewModel)
    {
        var locations = viewModel.Stores
            .Where(store => store.Location is not null)
            .Select(store => store.Location)
            .ToArray();

        if (locations.Length == 0 && viewModel.MapCenter is { } fallbackCenter)
        {
            locations = [fallbackCenter];
        }

        if (locations.Length == 0)
        {
            return;
        }

        var center = viewModel.MapCenter ?? locations[0];
        var radiusKm = locations.Length == 1
            ? 0.5
            : Math.Max(0.5, locations.Max(location => Location.CalculateDistance(center, location, DistanceUnits.Kilometers)));

        MapControl.MoveToRegion(MapSpan.FromCenterAndRadius(center, Distance.FromKilometers(radiusKm)));
    }

    private async void Pin_MarkerClicked(Object sender, PinClickedEventArgs e)
    {
        e.HideInfoWindow = true;

        if (sender is not Pin pin)
        {
            return;
        }

        await pin.Location.OpenMapsAsync();
    }
}
