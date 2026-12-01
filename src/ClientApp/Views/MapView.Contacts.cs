#if WINDOWS || MAP_AMAP
#nullable enable
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Models.Shops;
using CommunityToolkit.Maui.Storage;
using EShop.Maui.Amap;

namespace eShop.ClientApp.Views;

public partial class MapView
{
    private bool _contactInProgress;

    private static bool HasCoordinates(NearbyShop shop) =>
        shop.Latitude is >= -90 and <= 90 && shop.Longitude is >= -180 and <= 180 &&
        (shop.Latitude != 0 || shop.Longitude != 0);

    private async Task OpenContactAsync(string kind)
    {
        if (_contactInProgress || _viewModel.SelectedShop is not { } shop) return;
        if (kind switch
            {
                "phone" => string.IsNullOrWhiteSpace(shop.Phone),
                "wechat" => string.IsNullOrWhiteSpace(shop.WeChatId) && string.IsNullOrWhiteSpace(shop.WeChatQrUrl),
                "nav" => !HasCoordinates(shop),
                "message" => false,
                _ => true
            }) return;

        var service = Handler?.MauiContext?.Services.GetService<ShopRegistrationService>();
        if (service is null) return;
        _contactInProgress = true;
        try
        {
            if(kind=="message")
            {
                await OpenMapShopMessageAsync(service,shop);
                return;
            }
            if (kind == "phone" && !await DisplayAlertAsync("联系店铺", $"拨打 {shop.Phone}？", "确认", "取消"))
                return;
            if (_viewModel.SelectedShop?.Id != shop.Id) return;

            await service.RecordContactAsync(shop.Id, kind);
            if (_viewModel.SelectedShop?.Id != shop.Id) return;
            switch (kind)
            {
                case "phone":
                    var uri = new Uri($"tel:{shop.Phone}");
                    if (await Launcher.Default.CanOpenAsync(uri) && await Launcher.Default.OpenAsync(uri)) break;
                    await Clipboard.Default.SetTextAsync(shop.Phone);
                    await DisplayAlertAsync("联系店铺", "已复制号码。", "确定");
                    break;
                case "wechat" when !string.IsNullOrWhiteSpace(shop.WeChatQrUrl):
                    var bytes = await service.FetchContactQrAsync(shop.Id);
                    var dialog = new ContentPage { Title = "微信二维码" };
                    var close = new Button { Text = "关闭" };
                    var save = new Button { Text = "保存二维码" };
                    close.Clicked += async (_, _) => await Navigation.PopModalAsync();
                    save.Clicked += async (_, _) =>
                    {
                        using var stream = new MemoryStream(bytes, writable: false);
                        await FileSaver.Default.SaveAsync("wechat-qr.png", stream, CancellationToken.None);
                    };
                    dialog.Content = new VerticalStackLayout
                    {
                        Padding = 24, Spacing = 12,
                        Children =
                        {
                            new Label { Text = "请使用微信扫一扫。", HorizontalOptions = LayoutOptions.Center },
                            new Image { HeightRequest = 240, WidthRequest = 240, Source = ImageSource.FromStream(() => new MemoryStream(bytes, writable: false)) },
                            save, close
                        }
                    };
                    await Navigation.PushModalAsync(dialog);
                    break;
                case "wechat":
                    await Clipboard.Default.SetTextAsync(shop.WeChatId);
                    await DisplayAlertAsync("联系店铺", "已复制微信号，请打开微信搜索。", "确定");
                    break;
                case "nav":
                    await ExternalMapLauncher.OpenPinAsync(new GeoPoint(shop.Latitude, shop.Longitude), shop.Name, shop.Address);
                    break;
            }
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or HttpRequestException or FeatureNotSupportedException)
        {
            await DisplayAlertAsync("联系店铺", error is InvalidOperationException ? error.Message : "联系操作暂不可用。", "确定");
        }
        finally
        {
            _contactInProgress = false;
        }
    }

    private async Task OpenMapShopMessageAsync(ShopRegistrationService service,NearbyShop shop)
    {
        var customers=Handler?.MauiContext?.Services.GetService<eShop.ClientApp.Services.Identity.CustomerContext>();
        var scope=customers?.Current.Scope;
        if(scope?.IsAuthenticated!=true){await DisplayAlertAsync("联系店主","请先登录，再与店主沟通。","确定");return;}
        await Navigation.PushModalAsync(new ContactDirectoryPage(service,customers!,scope,shop:shop.Id));
    }
}
#endif
