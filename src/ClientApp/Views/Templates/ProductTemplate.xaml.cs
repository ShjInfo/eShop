namespace eShop.ClientApp.Views.Templates;

public partial class ProductTemplate : ContentView
{
#if WINDOWS
    private Microsoft.UI.Xaml.UIElement _tapRoot;
    private readonly Microsoft.UI.Xaml.Input.TappedEventHandler _tapHandler;

    protected override void OnHandlerChanged()
    {
        if (_tapRoot is not null)
            _tapRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.TappedEvent, _tapHandler);
        _tapRoot = null;
        base.OnHandlerChanged();
        if (Handler?.PlatformView is Microsoft.UI.Xaml.UIElement root)
        {
            // Include nested text and images without treating button clicks as card clicks.
            _tapRoot = root;
            root.AddHandler(Microsoft.UI.Xaml.UIElement.TappedEvent, _tapHandler, true);
        }
    }

    private void OnNativeTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs args)
    {
        // Quick add retains its own click behavior.
        for (var source = args.OriginalSource as Microsoft.UI.Xaml.DependencyObject;
             source is not null && source != _tapRoot;
             source = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(source))
            if (source is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return;
        if (OpenDetailsCommand?.CanExecute(BindingContext) != true) return;
        args.Handled = true;
        OpenDetailsCommand.Execute(BindingContext);
    }
#endif
    public static readonly BindableProperty OpenDetailsCommandProperty = BindableProperty.Create(nameof(OpenDetailsCommand),
        typeof(System.Windows.Input.ICommand), typeof(ProductTemplate));
    public System.Windows.Input.ICommand OpenDetailsCommand
    {
        get => (System.Windows.Input.ICommand)GetValue(OpenDetailsCommandProperty);
        set => SetValue(OpenDetailsCommandProperty, value);
    }
    private async void CopyProductLinkClicked(object sender, EventArgs args)
    {
        if (BindingContext is not eShop.ClientApp.Models.Catalog.CatalogItem item) return;
        try
        {
            var settings = Handler?.MauiContext?.Services.GetService<Services.Settings.ISettingsService>();
            var link = Services.Catalog.ProductShareLinks.Create(settings?.GatewayCatalogEndpointBase ??
                Services.Settings.LocalBackendEndpoints.Gateway, item);
            await Clipboard.Default.SetTextAsync(link);
        }
        catch (Exception error)
        {
            Handler?.MauiContext?.Services.GetService<Services.Feedback.IUserFeedbackService>()?
                .PublishException(error, "复制商品链接", "未能复制商品链接，请重试。");
        }
    }

    public static readonly BindableProperty AddToCartCommandProperty = BindableProperty.Create(nameof(AddToCartCommand),
        typeof(System.Windows.Input.ICommand), typeof(ProductTemplate));
    public System.Windows.Input.ICommand AddToCartCommand
    {
        get => (System.Windows.Input.ICommand)GetValue(AddToCartCommandProperty);
        set => SetValue(AddToCartCommandProperty, value);
    }

    private void AddPointerEntered(object sender, PointerEventArgs args)
    {
        QuickAddButton.BackgroundColor = Color.FromArgb("#E1251B");
        QuickAddButton.BorderColor = Color.FromArgb("#E1251B");
        QuickAddButton.Source = "catalog_add_hover.png";
        QuickAddButton.Opacity = 0.9;
        _ = QuickAddButton.ScaleToAsync(1.18, 120, Easing.CubicOut);
    }

    private void AddPointerExited(object sender, PointerEventArgs args)
    {
        QuickAddButton.BackgroundColor = Color.FromArgb("#E8F5EC");
        QuickAddButton.BorderColor = Color.FromArgb("#A3CBB0");
        QuickAddButton.Source = "catalog_add.png";
        QuickAddButton.Opacity = 0.72;
        _ = QuickAddButton.ScaleToAsync(1, 120, Easing.CubicOut);
    }

    private IDispatcherTimer _countdownTimer;

    public ProductTemplate()
    {
#if WINDOWS
        _tapHandler = OnNativeTapped;
#endif
        InitializeComponent();
#if WINDOWS
        // Windows uses the routed event above so nested text and images behave alike.
        ((Border)Content).GestureRecognizers.Clear();
#endif
        Loaded += (_, _) => StartCountdown();
        Unloaded += (_, _) => _countdownTimer?.Stop();
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (IsLoaded) StartCountdown();
    }

    private void StartCountdown()
    {
        _countdownTimer?.Stop();
        if (BindingContext is not eShop.ClientApp.Models.Catalog.CatalogItem item) return;
        item.RefreshPromotion(DateTimeOffset.UtcNow);
        if (!item.HasCountdown) return;
        if (_countdownTimer is null)
        {
            _countdownTimer = Dispatcher.CreateTimer();
            _countdownTimer.Interval = TimeSpan.FromSeconds(1);
            _countdownTimer.Tick += (_, _) =>
            {
                if (BindingContext is not eShop.ClientApp.Models.Catalog.CatalogItem current) { _countdownTimer.Stop(); return; }
                current.RefreshCountdown(DateTimeOffset.UtcNow);
                if (!current.HasCountdown) _countdownTimer.Stop();
            };
        }
        _countdownTimer.Start();
    }
}
