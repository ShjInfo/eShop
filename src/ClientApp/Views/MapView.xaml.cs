using Microsoft.Maui.Controls.Maps;
using Microsoft.Maui.Maps;
using Map = Microsoft.Maui.Controls.Maps.Map;

namespace eShop.ClientApp.Views;

#nullable enable

public partial class MapView
{
    private readonly MapViewModel _viewModel;
    private bool _mapSubscribed;
    private bool _mapInitialized;

    public MapView(MapViewModel viewModel, Services.Shops.IShopApplicationService shops, CatalogViewModel customerHeader)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        viewModel.PageCreated();
#if WINDOWS
        Title = "地图";
        Content = CreateWindowsMap(shops.PublicUrl("map.html"));
#else
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        MapControl.PropertyChanged += OnVisibleRegionChanged;
#endif
        ConfigureCustomerHeader(customerHeader);
    }

    protected override void OnAppearing()
    {
        _viewModel.SetVisible(true);
        _ = RefreshCustomerHeaderAsync();
        base.OnAppearing();
#if WINDOWS
        SubscribeWindowsMap();
#endif
    }

    protected override void OnDisappearing()
    {
        _viewModel.SetVisible(false);
#if WINDOWS
        UnsubscribeWindowsMap();
#endif
        base.OnDisappearing();
    }

#if WINDOWS
    private View CreateWindowsContent()
    {
        var radius = new Picker { Title = "周边范围", ItemsSource = _viewModel.RadiusOptions.ToList(),
            ItemDisplayBinding = new Binding(".", stringFormat: "{0} 米") };
        radius.SetBinding(Picker.SelectedItemProperty, nameof(MapViewModel.RadiusMeters), BindingMode.OneWay);
        radius.SelectedIndexChanged += OnRadiusSelected;
        var loading = new Label { Text = "正在加载附近店铺…" };
        loading.SetBinding(IsVisibleProperty, nameof(MapViewModel.IsLoading));
        var notice = new Label { LineBreakMode = LineBreakMode.WordWrap };
        notice.SetBinding(IsVisibleProperty, nameof(MapViewModel.HasMapNotice));
        notice.SetBinding(Label.TextProperty, nameof(MapViewModel.MapNotice));
        var locate = new Button { Text = "定位到当前位置", HorizontalOptions = LayoutOptions.Start };
        locate.SetBinding(Button.CommandProperty, nameof(MapViewModel.LocateCurrentPositionCommand));
        var quota = new Label();
        quota.SetBinding(Label.TextProperty, nameof(MapViewModel.QuotaHint));
        quota.SetBinding(IsVisibleProperty, nameof(MapViewModel.HasQuota));

        var list = new CollectionView
        {
            EmptyView = "暂无附近店铺，请定位后刷新。",
            SelectionMode = SelectionMode.Single,
            RemainingItemsThreshold = 3,
            ItemTemplate = new DataTemplate(() =>
            {
                var name = new Label { FontAttributes = FontAttributes.Bold };
                var cover = new Image { WidthRequest = 72, HeightRequest = 48, Aspect = Aspect.AspectFill };
                cover.SetBinding(Image.SourceProperty, nameof(eShop.ClientApp.Services.Shops.NearbyShop.CoverImageUrl));
                name.SetBinding(Label.TextProperty, nameof(eShop.ClientApp.Services.Shops.NearbyShop.Name));
                var distance = new Label();
                distance.SetBinding(Label.TextProperty, new Binding(
                    nameof(eShop.ClientApp.Services.Shops.NearbyShop.DistanceMeters), stringFormat: "{0} 米"));
                var rating = new Label();
                rating.SetBinding(Label.TextProperty, new Binding(
                    nameof(eShop.ClientApp.Services.Shops.NearbyShop.Rating),
                    stringFormat: "评分 {0:0.##}") { TargetNullValue = "暂无评分" });
                var status = new Label { Text = "已打烊" };
                var open = new DataTrigger(typeof(Label))
                {
                    Binding = new Binding(nameof(eShop.ClientApp.Services.Shops.NearbyShop.IsOpen)), Value = true
                };
                open.Setters.Add(new Setter { Property = Label.TextProperty, Value = "营业中" });
                status.Triggers.Add(open);
                return new VerticalStackLayout
                {
                    Padding = new Thickness(0, 8),
                    Spacing = 4,
                    Children = { new HorizontalStackLayout { Spacing = 12, Children = { cover, name } },
                        new HorizontalStackLayout { Spacing = 12, Children = { distance, rating, status } } }
                };
            })
        };
        list.SelectionChanged += (_, args) =>
        {
            if (args.CurrentSelection.FirstOrDefault() is Services.Shops.NearbyShop shop)
            {
                _viewModel.SelectShopCommand.Execute(shop);
                list.SelectedItem = null;
            }
        };
        list.SetBinding(ItemsView.ItemsSourceProperty, nameof(MapViewModel.NearbyShops));
        list.SetBinding(ItemsView.RemainingItemsThresholdReachedCommandProperty, nameof(MapViewModel.LoadMoreCommand));
        var header = new VerticalStackLayout
        {
            Spacing = 8,
            Children = { new Label { Text = "Windows 地图待开通，以下为附近店铺", LineBreakMode = LineBreakMode.WordWrap }, locate, radius, quota, loading, notice }
        };
        var grid = new Grid
        {
            Padding = 16,
            RowSpacing = 8,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) }
        };
        grid.Add(header);
        grid.Add(list, 0, 1);
        grid.Add(new MapShopPreview(), 0, 2);
        return grid;
    }
#endif
    private void OnVisibleRegionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Map.VisibleRegion) && MapControl.VisibleRegion is { } region)
            _ = _viewModel.CameraIdleAsync(region.Center.Latitude, region.Center.Longitude);
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        if (!_mapSubscribed)
        {
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            _mapSubscribed = true;
            if (!_mapInitialized)
            {
                _mapInitialized = true;
                MoveToView(_viewModel);
            }
        }
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        if (_mapSubscribed)
        {
            _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _mapSubscribed = false;
        }
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if ((e.PropertyName is nameof(MapViewModel.MapCenter) or nameof(MapViewModel.RadiusMeters)) &&
            BindingContext is MapViewModel viewModel)
        {
            MoveToView(viewModel);
        }
    }

    private void MoveToView(MapViewModel viewModel)
    {
        if (viewModel.MapCenter is { } center)
            MapControl.MoveToRegion(MapSpan.FromCenterAndRadius(center, Distance.FromMeters(viewModel.RadiusMeters)));
    }

    private void OnMapClicked(object? sender, MapClickedEventArgs e) => _viewModel.ClearShopCommand.Execute(null);

    private void Pin_MarkerClicked(object sender, PinClickedEventArgs e)
    {
        e.HideInfoWindow = true;

        if (sender is not Pin { BindingContext: Store store } ||
            _viewModel.SelectPin(store.ShopId) is not { } center) return;
        var region = MapControl.VisibleRegion;
        MapControl.MoveToRegion(region is null
            ? MapSpan.FromCenterAndRadius(center, Distance.FromKilometers(0.5))
            : new MapSpan(center, region.LatitudeDegrees, region.LongitudeDegrees));
    }
}
