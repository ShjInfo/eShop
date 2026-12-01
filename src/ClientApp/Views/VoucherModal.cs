namespace eShop.ClientApp.Views;

// A focused modal above the finance page. It removes itself when the page scope ends,
// so switching shop or leaving the page cannot leave a stale picker on screen.
internal sealed class VoucherModal : ContentView
{
    private readonly Grid _surface;
    private readonly Border _panel;
    private readonly CancellationTokenRegistration _registration;
    private readonly double _maxWidth;
    private readonly double _maxHeight;
    private readonly Action _closed;
    private bool _isClosed;

    internal VoucherModal(Grid surface, View content, CancellationToken ct, Action closed = null,
        double maxWidth = 640, double maxHeight = 700)
    {
        _surface = surface;
        _maxWidth = maxWidth;
        _maxHeight = maxHeight;
        _closed = closed;
        ZIndex = 50;
        AutomationId = "VoucherModal";
        var shade = new BoxView { Color = Color.FromArgb("#66000000") };
        var dismiss = new TapGestureRecognizer();
        dismiss.Tapped += (_, _) => Close();
        shade.GestureRecognizers.Add(dismiss);
        _panel = new Border
        {
            Content = content,
            Padding = 0,
            Stroke = Colors.Transparent,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };
        _panel.SetAppThemeColor(VisualElement.BackgroundColorProperty, Colors.White, Color.FromArgb("#1E293B"));
        Content = new Grid { Children = { shade, _panel } };
        surface.Children.Add(this);
        _registration = ct.Register(() => MainThread.BeginInvokeOnMainThread(Close));
    }

    internal void Close()
    {
        if (_isClosed)
            return;
        _isClosed = true;
        _registration.Dispose();
        _panel.Content = null;
        _surface.Children.Remove(this);
        _closed?.Invoke();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width <= 32 || height <= 32)
            return;
        _panel.WidthRequest = Math.Min(_maxWidth, width - 24);
        _panel.MaximumHeightRequest = Math.Min(_maxHeight, height - 24);
    }
}
