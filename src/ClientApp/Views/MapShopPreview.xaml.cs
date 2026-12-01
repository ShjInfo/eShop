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

    private Microsoft.Maui.Dispatching.IDispatcherTimer? _rotation;
    private bool _pointerInside;
    private DateTimeOffset _pauseUntil;
    public MapShopPreview()
    {
        InitializeComponent();
        FeaturedDrawer.PropertyChanged += OnDrawerChanged;
        Loaded+=(_,_)=>{_rotation??=Dispatcher.CreateTimer();_rotation.Interval=TimeSpan.FromSeconds(4.5);_rotation.Tick-=Rotate;_rotation.Tick+=Rotate;_rotation.Start();};
        Unloaded+=(_,_)=>_rotation?.Stop();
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

        FeaturedDrawer.TranslationY = 16;
        await FeaturedDrawer.TranslateToAsync(0, 0, 220, Easing.CubicOut);
    }

    private void OnFeaturedSizeChanged(object? sender,EventArgs e){if(FeaturedDrawer.Width>0){var height=FeaturedDrawer.Width/1.6;if(Math.Abs(FeaturedDrawer.HeightRequest-height)>1)FeaturedDrawer.HeightRequest=height;}}
    private void OnFeaturedPointerEntered(object? sender,PointerEventArgs e)=>_pointerInside=true;
    private void OnFeaturedPointerExited(object? sender,PointerEventArgs e)=>_pointerInside=false;
    private void Rotate(object? sender,EventArgs e){if(IsVisible&&FeaturedDrawer.IsVisible&&!_pointerInside&&DateTimeOffset.UtcNow>=_pauseUntil)Move(1);}
    private void Move(int step){if(BindingContext is MapViewModel vm&&vm.FeaturedRows.Count>1)FeaturedCarousel.Position=(FeaturedCarousel.Position+step+vm.FeaturedRows.Count)%vm.FeaturedRows.Count;}
    private void OnPreviousFeatured(object? sender,EventArgs e){_pauseUntil=DateTimeOffset.UtcNow.AddSeconds(15);Move(-1);}
    private void OnNextFeatured(object? sender,EventArgs e){_pauseUntil=DateTimeOffset.UtcNow.AddSeconds(15);Move(1);}
    private void OnEnterShopPressed(object? sender,EventArgs e)
    {
        _pauseUntil=DateTimeOffset.UtcNow.AddSeconds(15);
        if(BindingContext is MapViewModel model&&FeaturedCarousel.CurrentItem is FeaturedProductRow row&&model.FeaturedRows.Contains(row))
            model.CurrentFeatured=row;
    }
}
