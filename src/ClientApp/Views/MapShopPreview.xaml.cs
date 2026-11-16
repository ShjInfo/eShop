#nullable enable
using System.ComponentModel;

namespace eShop.ClientApp.Views;

public partial class MapShopPreview : ContentView
{
    public static readonly BindableProperty ShowShopCardProperty =
        BindableProperty.Create(nameof(ShowShopCard), typeof(bool), typeof(MapShopPreview), true);

    public bool ShowShopCard
    {
        get => (bool)GetValue(ShowShopCardProperty);
        set => SetValue(ShowShopCardProperty, value);
    }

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

        FeaturedDrawer.TranslationX = FeaturedDrawer.WidthRequest;
        await FeaturedDrawer.TranslateToAsync(0, 0, 220, Easing.CubicOut);
    }

    private async void OnProductTapped(object? sender, TappedEventArgs e)
    {
        if (BindingContext is MapViewModel viewModel && e.Parameter is FeaturedProductRow row)
            await viewModel.OpenFeaturedProductCommand.ExecuteAsync(row);
    }
}
