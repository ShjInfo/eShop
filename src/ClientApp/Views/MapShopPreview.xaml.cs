#nullable enable
using System.ComponentModel;

namespace eShop.ClientApp.Views;

public partial class MapShopPreview : ContentView
{
    public MapShopPreview()
    {
        InitializeComponent();
        FeaturedDrawer.PropertyChanged += OnDrawerChanged;
    }

    private async void OnDrawerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != IsVisibleProperty.PropertyName) return;
        FeaturedDrawer.CancelAnimations();
        if (!FeaturedDrawer.IsVisible)
        {
            FeaturedDrawer.TranslationX = 0;
            return;
        }

        FeaturedDrawer.TranslationX = Width > 0 ? Width : 260;
        await FeaturedDrawer.TranslateToAsync(0, 0, 220, Easing.CubicOut);
    }

    private async void OnProductClicked(object? sender, EventArgs e)
    {
        if (BindingContext is MapViewModel viewModel && sender is Button { CommandParameter: FeaturedProductRow row })
            await viewModel.OpenFeaturedProductCommand.ExecuteAsync(row);
    }
}
