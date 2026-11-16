#nullable enable
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

internal sealed class ShopContactSettingsPage : ContentPage
{
    private const int MaxQrBytes = 256 * 1024;
    private readonly ShopRegistrationService _service;
    private readonly int _shopId;
    private readonly bool _review;
    private readonly Entry _phone = new() { Placeholder = "店铺电话", Keyboard = Keyboard.Telephone, MaxLength = 16 };
    private readonly Entry _wechat = new() { Placeholder = "店铺微信号", MaxLength = 64 };
    private readonly Switch _showPhone = new();
    private readonly Switch _showWechat = new();
    private readonly Image _preview = new() { HeightRequest = 160, WidthRequest = 160, IsVisible = false };
    private readonly Label _message = new();
    private byte[]? _qr;
    private Guid? _revision;

    private ShopContactSettingsPage(ShopRegistrationService service, int shopId, bool review, ShopContactSettings settings)
    {
        _service = service;
        _shopId = shopId;
        _review = review;
        _revision = settings.Revision;
        Title = review ? "联系资料审核" : "店铺联系方式";
        _phone.Text = settings.Phone;
        _wechat.Text = settings.WeChatId;
        _phone.IsReadOnly = _wechat.IsReadOnly = review;
        _showPhone.IsEnabled = _showWechat.IsEnabled = !review;
        _showPhone.IsToggled = settings.ShowPhone;
        _showWechat.IsToggled = settings.ShowWechat;
        ShowQr(settings.Qr);
        _message.Text = review
            ? "审核电话、微信号及二维码后，批准展示或驳回。"
            : settings.Revision.HasValue ? "当前资料待平台审核。" : "关闭展示立即生效。启用或修改联系方式须经平台审核。";

        var form = new VerticalStackLayout
        {
            Padding = 24, Spacing = 12, MaximumWidthRequest = 520,
            Children =
            {
                new Label { Text = Title, FontSize = 24 },
                _message, _phone, Row("展示电话", _showPhone),
                _wechat, Row("展示微信", _showWechat), _preview
            }
        };
        if (review)
        {
            AddAction(form, "批准展示", () => SaveAsync(true));
            AddAction(form, "驳回", () => SaveAsync(false));
        }
        else
        {
            AddAction(form, "选择 PNG 二维码", PickQrAsync);
            AddAction(form, "移除二维码", () => { ShowQr(null); return Task.CompletedTask; });
            AddAction(form, "提交平台审核", () => SaveAsync(true));
        }
        AddAction(form, "关闭", async () => await Navigation.PopModalAsync());
        Content = new ScrollView { Content = form };
    }

    internal static async Task OpenAsync(Page owner, int shopId, bool review)
    {
        if (owner.Handler?.MauiContext?.Services.GetService<ShopRegistrationService>() is not { } service) return;
        try
        {
            var settings = await service.LoadContactSettingsAsync(shopId, review);
            await owner.Navigation.PushModalAsync(new ShopContactSettingsPage(service, shopId, review, settings));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException)
        {
            await owner.DisplayAlertAsync("联系方式", e.Message, "关闭");
        }
    }

    private static View Row(string title, Switch toggle) => new HorizontalStackLayout
    {
        Spacing = 10,
        Children = { new Label { Text = title, VerticalOptions = LayoutOptions.Center }, toggle }
    };

    private void AddAction(Layout layout, string title, Func<Task> execute)
    {
        var button = new Button { Text = title };
        layout.Add(button);
        button.Clicked += async (_, _) =>
        {
            layout.IsEnabled = false;
            try { await execute(); }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                _message.Text = e.Message;
            }
            finally { layout.IsEnabled = true; }
        };
    }

    private async Task PickQrAsync()
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "选择 256 KiB 以内的 PNG 二维码" });
        if (file is null) return;
        await using var source = await file.OpenReadAsync();
        var buffer = new byte[MaxQrBytes + 1];
        var length = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > MaxQrBytes || length < 8 || !buffer.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            _message.Text = "请选择 256 KiB 以内的 PNG 图片。";
            return;
        }
        ShowQr(buffer[..length]);
        _message.Text = "二维码已选，提交后由平台审核。";
    }

    private void ShowQr(byte[]? image)
    {
        _qr = image;
        _preview.IsVisible = image is { Length: > 0 };
        _preview.Source = image is null ? null : ImageSource.FromStream(() => new MemoryStream(image, writable: false));
    }

    private async Task SaveAsync(bool approve)
    {
        if (_review)
        {
            if (_revision is not { } revision ||
                !await DisplayAlertAsync("联系资料审核", approve ? "批准这版联系资料？" : "驳回这版联系资料？", "确定", "取消"))
                return;
            await _service.ReviewContactSettingsAsync(_shopId, new(revision, approve));
            await Navigation.PopModalAsync();
            return;
        }

        await _service.SubmitContactSettingsAsync(_shopId, new(_phone.Text, _wechat.Text, _qr,
            _showPhone.IsToggled, _showWechat.IsToggled));
        _message.Text = "已提交平台审核。关闭展示的选项已生效。";
    }
}
