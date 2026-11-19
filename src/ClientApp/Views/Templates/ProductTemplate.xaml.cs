namespace eShop.ClientApp.Views.Templates;

public partial class ProductTemplate : ContentView
{
#if WINDOWS
    private Microsoft.UI.Xaml.UIElement _doubleTapRoot;
    private readonly Microsoft.UI.Xaml.Input.DoubleTappedEventHandler _doubleTapHandler;

    protected override void OnHandlerChanged()
    {
        if (_doubleTapRoot is not null)
            _doubleTapRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.DoubleTappedEvent, _doubleTapHandler);
        _doubleTapRoot = null;
        base.OnHandlerChanged();
        if (Handler?.PlatformView is Microsoft.UI.Xaml.UIElement root)
        {
            // TextBlock may handle DoubleTapped before MAUI's parent recognizer sees it.
            _doubleTapRoot = root;
            root.AddHandler(Microsoft.UI.Xaml.UIElement.DoubleTappedEvent, _doubleTapHandler, true);
        }
    }

    private void OnNativeDoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs args)
    {
        // Buttons retain their own click behavior; a double click on + must not open details.
        for (var source = args.OriginalSource as Microsoft.UI.Xaml.DependencyObject;
             source is not null && source != _doubleTapRoot;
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
        _doubleTapHandler = OnNativeDoubleTapped;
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
