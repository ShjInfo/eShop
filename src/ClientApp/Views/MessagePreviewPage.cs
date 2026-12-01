using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views;

public sealed class MessagePreviewPage : ContentPage
{
    private static bool _opening;
    internal static async Task ShowAsync()
    {
        var shell = Shell.Current;
        if (_opening || shell.Navigation.ModalStack.Any(p => p is MessagePreviewPage or ShopChatListPage or ShopChatPage)) return;
        _opening = true;
        try
        {
            var services = shell.Handler.MauiContext.Services;
            var customers = services.GetRequiredService<CustomerContext>();
            await shell.Navigation.PushModalAsync(new MessagePreviewPage(new MessagePreviewReader(services.GetRequiredService<IPlatformMessageService>(), customers), customers, services.GetRequiredService<IShopContext>()), false);
        }
        finally { _opening = false; }
    }
    private readonly MessagePreviewReader _reader;
    private readonly CustomerContext _customers;
    private readonly IShopContext _shops;
    private readonly int? _browseShopId;
    private readonly CustomerContext.Scope _customer;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly MessagePreviewCursor _cursor = new();
    private readonly VerticalStackLayout _items = new() { Spacing = 8 };
    private readonly Label _status = new() { Text = "正在读取私信…", FontSize = 14, TextColor = Color.FromArgb("#6B7280"), HorizontalTextAlignment = TextAlignment.Center };
    private readonly Border _statusPanel = new() { Margin = new(16,0), Padding = new(12,24), Stroke = Color.FromArgb("#C9C3B4"), BackgroundColor = Color.FromArgb("#FBFAF6"), StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 } };
    private readonly Label _unread = new() { Text = "未读 0 条", FontSize = 12, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#0E6B5C"), VerticalOptions = LayoutOptions.Center };
    private readonly ImageButton _previous = PagerButton("notification_previous.png");
    private readonly ImageButton _next = PagerButton("notification_next.png");
    private static ImageButton PagerButton(string image) => new() { Source = image, WidthRequest = 36, HeightRequest = 36, Padding = 10, CornerRadius = 9, BorderWidth = 1, BorderColor = Color.FromArgb("#C9C3B4"), BackgroundColor = Colors.White };
    private readonly Label _position = new() { Text = "0/0", FontSize = 12, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.Center };
    private readonly CheckBox _onlyUnread = new() { WidthRequest = 32, HeightRequest = 32, Color = Color.FromArgb("#0E6B5C") };
    private readonly Button _refresh = new() { Text = "有新通知，点击刷新", FontSize = 12, IsVisible = false, BackgroundColor = Color.FromArgb("#EAF4EE"), TextColor = Color.FromArgb("#15563C") };
    private MessagePreviewSnapshot _snapshot, _pending;
    private int _latestUnread;
    private bool _closing, _marking;
    private string PreferenceKey => "message-notification-unread-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_customer.Environment.ToString() + "|" + _customer.UserId)));
    public MessagePreviewPage(MessagePreviewReader reader, CustomerContext customers, IShopContext shops)
    {
        _reader = reader; _customers = customers; _customer = customers.Current.Scope; _shops = shops; _browseShopId = shops.CurrentShopId; Title = "私信通知";
        var close = new Button { Text = "×", FontSize = 20, WidthRequest = 36, HeightRequest = 36, Padding = 0, BackgroundColor = Colors.Transparent, TextColor = Colors.Gray };
        close.Clicked += async (_, _) => await DismissAsync();
        SemanticProperties.SetDescription(close, "关闭私信通知");
        SemanticProperties.SetDescription(_previous, "上一条，更新的通知");
        SemanticProperties.SetDescription(_next, "下一条，更早的通知");
        SemanticProperties.SetDescription(_onlyUnread, "只看未读");
        var heading = new Grid { Padding = new(16,12), ColumnSpacing = 4, ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)] };
        heading.Add(new Label { Text = "私信通知", FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#22272B"), VerticalTextAlignment = TextAlignment.Center });
        heading.Add(new Border { Padding = new(6,3), VerticalOptions = LayoutOptions.Center, Content = _unread, Stroke = Color.FromArgb("#BCDED2"), BackgroundColor = Color.FromArgb("#E2F2EC"), StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 99 } },1);
        var pager = new Grid { ColumnSpacing = 2, ColumnDefinitions = [new(GridLength.Auto),new(new GridLength(30)),new(GridLength.Auto)] };
        pager.Add(_previous); pager.Add(_position,1); pager.Add(_next,2); heading.Add(pager,2); heading.Add(close,3);
        try { _onlyUnread.IsChecked = ReadPreference(); } catch { }
        _cursor.Filter(_onlyUnread.IsChecked);
        _previous.Clicked += (_, _) => { _cursor.Move(-1); Render(); };
        _next.Clicked += (_, _) => { _cursor.Move(1); Render(); };
        _onlyUnread.CheckedChanged += (_, args) =>
        {
            _cursor.Filter(args.Value);
            try { SavePreference(args.Value); } catch { }
            Render();
        };
        _refresh.Clicked += (_, _) => { if (_pending is { } pending) Apply(pending); };
        var filter = new Grid { Margin = new(16,0), IsVisible = _customer.IsAuthenticated, ColumnSpacing = 4, ColumnDefinitions = [new(new GridLength(32)), new(GridLength.Auto),new(GridLength.Star)] };
        filter.Add(_onlyUnread); filter.Add(new Label { Text = "只看未读", FontSize = 14, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center, TextColor = Color.FromArgb("#22272B") },1);
        filter.Add(new Label { Text = "翻看不会标记已读", FontSize = 11, TextColor = Color.FromArgb("#9AA1A8"), HorizontalTextAlignment = TextAlignment.End, VerticalOptions = LayoutOptions.Center },2);
        _statusPanel.Content = _status;
        _refresh.Margin = new(16,0);
        var body = new VerticalStackLayout { Spacing = 10, Children = { heading, new BoxView { HeightRequest = 1, Color = Color.FromArgb("#EEEAE0") }, filter, _refresh, new ScrollView { Margin = new(16,0), Content = _items, MaximumHeightRequest = 300 }, _statusPanel } };
        var left = new SwipeGestureRecognizer { Direction = SwipeDirection.Left };
        left.Swiped += (_, _) => { if (!_marking) { _cursor.Move(1); Render(); } };
        var right = new SwipeGestureRecognizer { Direction = SwipeDirection.Right };
        right.Swiped += (_, _) => { if (!_marking) { _cursor.Move(-1); Render(); } };
        _items.GestureRecognizers.Add(left); _items.GestureRecognizers.Add(right);
        if (_customer.IsAuthenticated)
        {
            var open = new Button { Text = "打开私信", AutomationId = "MessagePreviewMore", Margin = new(16,0,16,16), BackgroundColor = Color.FromArgb("#0E6B5C"), TextColor = Colors.White, CornerRadius = 12, MinimumHeightRequest = 46, FontSize = 15, FontAttributes = FontAttributes.Bold };
            open.Clicked += async (_, _) => { if (!_marking) await OpenPlatformMessagesAsync(); }; body.Add(open);
        }
        var panel = new Border { Content = body, Padding = 0, Stroke = Color.FromArgb("#E3DFD4"), StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 }, HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(16,16), BackgroundColor = Colors.White };
        var backdrop = new BoxView { Color = Color.FromArgb("#55000000") };
        var tap = new TapGestureRecognizer(); tap.Tapped += async (_, _) => await DismissAsync(); backdrop.GestureRecognizers.Add(tap);
        Content = new Grid { Children = { backdrop, panel } }; BackgroundColor = Colors.Transparent;
        SizeChanged += (_, _) => panel.WidthRequest = Math.Max(0,Math.Min(420,Width-32));
        Render(); _status.Text = "正在读取私信…";
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing(); _customers.Changed += ContextChanged; _shops.ShopChanged += ShopChanged;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var snapshot = await _reader.ReadAsync(timeout.Token);
            if (!Current() || _closing) return;
            Apply(snapshot); _ = WatchAsync();
        }
        catch (OperationCanceledException) { if (Current() && !_closing) ShowStatus("读取超时，请重新打开重试。"); }
        catch (Exception) { if (Current() && !_closing) ShowStatus("暂时无法读取，请重新打开私信通知。"); }
    }
    private void Apply(MessagePreviewSnapshot snapshot)
    {
        _snapshot = snapshot; _latestUnread = snapshot.Unread; _cursor.Replace(snapshot.Rows); _pending = null; _refresh.IsVisible = false;
        _customers.TrySetUnreadCount(_customer,snapshot.Unread); Render();
    }
    private async Task WatchAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30),_lifetime.Token);
                if (_marking) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var snapshot = await _reader.ReadAsync(timeout.Token);
                if (!Current() || _closing) return;
                _customers.TrySetUnreadCount(_customer,snapshot.Unread);
                _unread.Text = $"未读 {snapshot.Unread} 条";
                _latestUnread = snapshot.Unread;
                if (!_marking && _cursor.HasNew(snapshot.Rows)) { _pending = snapshot; _refresh.IsVisible = true; }
            }
            catch (OperationCanceledException) { if (_lifetime.IsCancellationRequested) return; }
            catch (Exception) { /* Keep the current notification during temporary disconnection. */ }
        }
    }
    private void Render()
    {
        _items.Clear();
        var total = _cursor.Visible.Length;
        _position.Text = $"{(total == 0 ? 0 : _cursor.Index + 1)}/{total}";
        _previous.IsEnabled = !_marking && _cursor.CanPrevious; _next.IsEnabled = !_marking && _cursor.CanNext;
        _previous.Opacity = _previous.IsEnabled ? 1 : .35; _next.Opacity = _next.IsEnabled ? 1 : .35;
        _onlyUnread.IsEnabled = !_marking; _refresh.IsEnabled = !_marking;
        _status.Text = !_customer.IsAuthenticated ? "登录后查看私信通知。" : total == 0 ? (_cursor.OnlyUnread ? "暂无未读通知。" : "暂无私信通知。") : "翻看不会标记已读，点通知或详情可查看回复。";
        _statusPanel.IsVisible = total == 0;
        _unread.Text = $"未读 {_latestUnread} 条";
        if (_cursor.Current is not { } row) return;
        var message = row.Message;
        var meta = new Grid { ColumnSpacing = 8, ColumnDefinitions = [new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)] };
        meta.Add(new BoxView { WidthRequest = 8, HeightRequest = 8, CornerRadius = 4, IsVisible = row.IsUnread, VerticalOptions = LayoutOptions.Center, Color = Color.FromArgb("#0E6B5C") });
        meta.Add(new Label { Text = message.FromName, FontSize = 15, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#22272B"), VerticalOptions = LayoutOptions.Center },1);
        meta.Add(new Label { Text = DateTime.SpecifyKind(message.CreatedOnUtc,DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm"), FontSize = 12, TextColor = Color.FromArgb("#9AA1A8"), VerticalOptions = LayoutOptions.Center },2);
        var text = new VerticalStackLayout { Spacing = 8, Children = {
            meta,
            new Label { Text = message.Subject, FontSize = 14, FontAttributes = row.IsUnread ? FontAttributes.Bold : FontAttributes.None, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation },
            new Label { Text = row.Summary, FontSize = 14, TextColor = Color.FromArgb("#444B52"), MaxLines = 3, LineBreakMode = LineBreakMode.TailTruncation } } };
        var tap = new TapGestureRecognizer(); tap.Tapped += async (_, _) => { if (!_marking) await OpenPlatformMessagesAsync(message.ThreadId); }; text.GestureRecognizers.Add(tap);
        var check = new CheckBox { IsChecked = !row.IsUnread, IsEnabled = row.IsUnread && !_marking, WidthRequest = 32, HeightRequest = 32, Color = Color.FromArgb("#0E6B5C") };
        SemanticProperties.SetDescription(check,"标记为已读");
        check.CheckedChanged += async (_, args) =>
        {
            if (!args.Value || _marking || !Current() || _closing) return;
            _marking = true; Render();
            try
            {
                var unread = await _reader.MarkReadAsync(_snapshot,message.ThreadId,_lifetime.Token);
                if (!Current() || _closing) return;
                _cursor.MarkRead(message.ThreadId); _snapshot = _snapshot with { Unread = unread }; _pending = null; _refresh.IsVisible = false;
                _latestUnread = unread;
            }
            catch (OperationCanceledException) { }
            catch (Exception) { if (Current() && !_closing) { _marking = false; Render(); ShowStatus("标记未确认，请重试或重新打开通知。"); return; } }
            finally { _marking = false; }
            if (Current() && !_closing) Render();
        };
        var details = new Button { Text = "详情", FontSize = 13, MinimumHeightRequest = 36, Padding = new(14,0), IsEnabled = !_marking, BackgroundColor = Colors.White, TextColor = Color.FromArgb("#22272B"), BorderWidth = 1, BorderColor = Color.FromArgb("#C9C3B4"), CornerRadius = 9 };
        details.Clicked += async (_, _) => await OpenPlatformMessagesAsync(message.ThreadId);
        var actions = new Grid { ColumnSpacing = 4, ColumnDefinitions = [new(new GridLength(32)),new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)] };
        actions.Add(check); actions.Add(new Label { Text = "已读", FontSize = 13, TextColor = Color.FromArgb("#6B7280"), VerticalOptions = LayoutOptions.Center },1); actions.Add(details,3);
        _items.Add(new Border { Padding = 14, Stroke = Color.FromArgb("#E3DFD4"), StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 }, BackgroundColor = Color.FromArgb("#FBFAF6"), Content = new VerticalStackLayout { Spacing = 10, Children = { text, new BoxView { HeightRequest = 1, Color = Color.FromArgb("#E3DFD4") }, actions } } });
    }
    private void ShowStatus(string text) { _statusPanel.IsVisible = true; _status.Text = text; }
    private bool Current() => _customers.IsCurrent(_customer) && _shops.CurrentShopId == _browseShopId;
    private bool ReadPreference()
    {
#if WINDOWS
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\eShop\ClientApp\MessageNotifications");
        return key?.GetValue(PreferenceKey) is int value && value == 1;
#else
        return Preferences.Default.Get(PreferenceKey, false);
#endif
    }
    private void SavePreference(bool value)
    {
#if WINDOWS
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\eShop\ClientApp\MessageNotifications");
        key.SetValue(PreferenceKey, value ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
#else
        Preferences.Default.Set(PreferenceKey, value);
#endif
    }
    private async Task OpenPlatformMessagesAsync(Guid? thread = null)
    {
        if (_closing || !Current() || !_customer.IsAuthenticated) return;
        var shell = Shell.Current; var service = shell.Handler.MauiContext.Services.GetRequiredService<ShopRegistrationService>();
        await DismissAsync();
        if (_customers.IsCurrent(_customer)) await shell.Navigation.PushModalAsync(new ShopChatListPage(service,_customers,thread),false);
    }
    private void ShopChanged(object sender, EventArgs e) => ContextChanged();
    private void ContextChanged() { if (!Current()) Dispatcher.Dispatch(async () => await DismissAsync()); }
    public async Task DismissAsync()
    {
        if (_closing) return; _closing = true; _lifetime.Cancel();
        if (Navigation.ModalStack.LastOrDefault() == this) await Navigation.PopModalAsync(false);
    }
    protected override void OnDisappearing()
    {
        _customers.Changed -= ContextChanged; _shops.ShopChanged -= ShopChanged; _lifetime.Cancel(); _items.Clear(); _unread.Text = ""; base.OnDisappearing();
    }
}
