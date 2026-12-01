#nullable enable
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Views;

public partial class CatalogView
{
    private Microsoft.Maui.Dispatching.IDispatcherTimer? _featuredTimer;
    private DateTimeOffset _featuredPauseUntil;
    private bool _featuredPointerInside;
    private int _automaticFeaturedPosition = -1;
    private bool _featuredRotationPaused;
    private bool _shopInteractionOpen;

    private void StartFeaturedRotation()
    {
#if WINDOWS
        if(_viewModel.IsShopMode){_featuredTimer?.Stop();return;}
#endif
        if (_featuredTimer is null)
        {
            _featuredTimer = Dispatcher.CreateTimer();
            _featuredTimer.Interval = TimeSpan.FromSeconds(5);
            _featuredTimer.Tick += (_, _) =>
            {
                if (!_catalogVisible || Shell.Current?.CurrentPage != this || _shopInteractionOpen ||
                    _featuredRotationPaused || _featuredPointerInside || DateTimeOffset.UtcNow < _featuredPauseUntil ||
                    _viewModel.FeaturedProducts.Count < 2) return;
                MoveFeatured(1, automatic: true);
            };
        }
        _featuredTimer.Start();
        _featuredPointerInside = false;
        UpdateFeaturedPosition();
        Dispatcher.Dispatch(UpdateIntroductionToggle);
    }

    private void PauseFeaturedForInteraction() => _featuredPauseUntil = DateTimeOffset.UtcNow.AddSeconds(15);
    private void PauseFeatured(object? sender, PointerEventArgs args) => _featuredPointerInside = true;
    private void ResumeFeatured(object? sender, PointerEventArgs args) { _featuredPointerInside = false; PauseFeaturedForInteraction(); }
    private void PreviousFeatured(object? sender, EventArgs args) => MoveFeatured(-1);
    private void NextFeatured(object? sender, EventArgs args) => MoveFeatured(1);
    private void ToggleFeaturedRotation(object? sender, EventArgs args)
    {
        _featuredRotationPaused = !_featuredRotationPaused;
        FeaturedPlayPause.Text = _featuredRotationPaused ? "播放" : "暂停";
        PauseFeaturedForInteraction();
    }
    private void MoveFeatured(int delta, bool automatic = false)
    {
        var count = _viewModel.FeaturedProducts.Count;
        if (count < 2) return;
        if (!automatic) PauseFeaturedForInteraction();
        var next = (FeaturedCarousel.Position + delta + count) % count;
        _automaticFeaturedPosition = automatic ? next : -1;
        FeaturedCarousel.Position = next;
        UpdateFeaturedPosition();
    }
    private void OnFeaturedPositionChanged(object? sender, PositionChangedEventArgs args)
    {
        if (args.CurrentPosition != _automaticFeaturedPosition) PauseFeaturedForInteraction();
        _automaticFeaturedPosition = -1;
        UpdateFeaturedPosition();
    }
    private void UpdateFeaturedPosition()
    {
        if (FeaturedPosition is null) return;
        var count = _viewModel.FeaturedProducts.Count;
        FeaturedPosition.Text = count == 0 ? "" : $"{Math.Min(FeaturedCarousel.Position + 1, count)} / {count}";
    }
    private void OnIntroductionSizeChanged(object? sender, EventArgs args) => Dispatcher.Dispatch(UpdateIntroductionToggle);
    private void UpdateIntroductionToggle()
    {
        if (ShopIntroductionLabel is null || IntroductionToggle is null) return;
        var trimmed = false;
#if WINDOWS
        if (ShopIntroductionLabel.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBlock text)
            trimmed = text.IsTextTrimmed;
#elif ANDROID
        if (ShopIntroductionLabel.Handler?.PlatformView is Android.Widget.TextView { Layout: { } layout })
            trimmed = layout.LineCount > 0 && layout.GetEllipsisCount(layout.LineCount - 1) > 0;
#else
        trimmed = _viewModel.ShopIntroduction.Length > 80;
#endif
        IntroductionToggle.IsVisible = _viewModel.HasShopIntroduction && (_viewModel.IsShopIntroductionExpanded || trimmed);
    }

    private async void OpenShopSupport(object? sender, EventArgs args)
    {
        if (_shopInteractionOpen || _viewModel.StorefrontShop is not { } shop) return;
        var scope = _viewModel.StorefrontCustomerScope;
        var service = Handler?.MauiContext?.Services.GetService<ShopRegistrationService>();
        if (service is null) return;
        _shopInteractionOpen = true;
        PauseFeaturedForInteraction();
        var compose = false;
        try
        {
            var actions = new List<string>();
            if (!string.IsNullOrWhiteSpace(shop.Phone)) actions.Add("拨打电话");
            if (!string.IsNullOrWhiteSpace(shop.WeChatId) || !string.IsNullOrWhiteSpace(shop.WeChatQrUrl)) actions.Add("微信联系");
            actions.Add("给店铺留言");
            var selected = await DisplayActionSheetAsync($"{shop.Name} · 客服", "取消", null, actions.ToArray());
            if (!_viewModel.MatchesStorefrontScope(shop.Id, scope)) return;
            if (selected == "给店铺留言")
            {
                compose = true;
            }
            if (selected == "拨打电话")
            {
                if (!await DisplayAlertAsync("联系本店", $"拨打 {shop.Phone}？", "拨打", "取消") ||
                    !_viewModel.MatchesStorefrontScope(shop.Id, scope)) return;
                await service.RecordContactAsync(shop.Id, "phone");
                if (!_viewModel.MatchesStorefrontScope(shop.Id, scope)) return;
                var uri = new Uri($"tel:{shop.Phone}");
                if (!await Launcher.Default.CanOpenAsync(uri) || !await Launcher.Default.OpenAsync(uri))
                {
                    await Clipboard.Default.SetTextAsync(shop.Phone!);
                    await DisplayAlertAsync("联系本店", "已复制电话号码。", "确定");
                }
            }
            else if (selected == "微信联系")
            {
                await service.RecordContactAsync(shop.Id, "wechat");
                if (!_viewModel.MatchesStorefrontScope(shop.Id, scope)) return;
                if (!string.IsNullOrWhiteSpace(shop.WeChatId))
                {
                    await Clipboard.Default.SetTextAsync(shop.WeChatId);
                    await DisplayAlertAsync("微信联系", "已复制本店微信号，请在微信搜索。", "确定");
                }
                else
                {
                    var bytes = await service.FetchContactQrAsync(shop.Id);
                    if (!_viewModel.MatchesStorefrontScope(shop.Id, scope)) return;
                    var page = new ContentPage { Title = $"{shop.Name} · 微信" };
                    var close = new Button { Text = "关闭" };
                    close.Clicked += async (_, _) => await Navigation.PopModalAsync();
                    page.Content = new VerticalStackLayout { Padding = 24, Spacing = 12, Children =
                    { new Label { Text = "请使用微信扫一扫联系本店" },
                      new Image { WidthRequest = 240, HeightRequest = 240, Source = ImageSource.FromStream(() => new MemoryStream(bytes, false)) }, close } };
                    await Navigation.PushModalAsync(page);
                }
            }
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or HttpRequestException or FeatureNotSupportedException)
        { await DisplayAlertAsync("客服", "暂时无法联系本店，请稍后重试。", "确定"); }
        finally { _shopInteractionOpen = false; }
        if (compose && _viewModel.MatchesStorefrontScope(shop.Id, scope)) OpenShopMessage(sender, args);
    }

    private async void OpenShopMessage(object? sender, EventArgs args)
    {
        if (_shopInteractionOpen || _viewModel.StorefrontShop is not { } shop) return;
        var scope=_viewModel.StorefrontCustomerScope;
        if(!scope.IsAuthenticated){await DisplayAlertAsync("联系店主","请先登录，再与店主沟通。","确定");return;}
        var service=Handler?.MauiContext?.Services.GetService<ShopRegistrationService>();
        var customers=Handler?.MauiContext?.Services.GetService<eShop.ClientApp.Services.Identity.CustomerContext>();
        if(service is null||customers is null)return;
        _shopInteractionOpen=true;PauseFeaturedForInteraction();
        var page=new ContactDirectoryPage(service,customers,scope,shop:shop.Id);
        page.Disappearing+=(_,_)=>_shopInteractionOpen=false;
        try{await Navigation.PushModalAsync(page);}
        catch(InvalidOperationException){_shopInteractionOpen=false;await DisplayAlertAsync("联系店主","暂时无法打开会话，请稍后重试。","确定");}
    }
}
