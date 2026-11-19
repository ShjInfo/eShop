namespace eShop.ClientApp.Views.Templates;

public partial class ProductTemplate : ContentView
{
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
        InitializeComponent();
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
