using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public partial class MyOrdersView
{
    private readonly MyOrdersViewModel _viewModel;

    public MyOrdersView(MyOrdersViewModel viewModel)
    {
        _viewModel = viewModel;
        BindingContext = viewModel;
        InitializeComponent();
    }

    private BarcodeScannerView _claimScanner;
    private bool _claiming;

    private async void OnClaimClicked(object sender, EventArgs e)
    {
        if (_claiming) return;
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS())
        {
            var method = await DisplayActionSheetAsync("认领线下订单", "取消", null, "扫码", "输入认领码");
            if (method == "扫码")
            {
                var camera = await BarcodeScanning.Methods.AskForRequiredPermissionAsync();
                if (_claimScanner is null)
                {
                    _claimScanner = new BarcodeScannerView { IsVisible = false, ZIndex = 100 };
                    _claimScanner.BarcodeDetected += async code => await ClaimAsync(code);
                    _claimScanner.CameraError += async _ => await DisplayAlertAsync("认领小票", "无法打开相机，可手动输入认领码。", "确定");
                    Microsoft.Maui.Controls.Grid.SetRowSpan(_claimScanner, 3);
                    OrdersLayout.Children.Add(_claimScanner);
                }
                _claimScanner.Open(camera);
                return;
            }
            if (method != "输入认领码") return;
        }
        var value = await DisplayPromptAsync("认领线下订单", "输入小票上的完整认领码。");
        if (value is not null) await ClaimAsync(value);
    }

    private async Task ClaimAsync(string code)
    {
        if (_claiming) return;
        _claiming = true;
        try
        {
            await _viewModel.ClaimPosAsync(code);
            await DisplayAlertAsync("认领小票", "认领成功，已加入我的订单。", "确定");
        }
        catch (Exception error) { await DisplayAlertAsync("认领小票", error.Message, "确定"); }
        finally { _claiming = false; }
    }

    private async void OnMemberClicked(object sender, EventArgs e)
    {
        var value = await DisplayPromptAsync("店铺会员码", "请输入收银员提供的店铺编号。", keyboard: Keyboard.Numeric);
        if (value is null) return;
        if (!int.TryParse(value, out var shop) || shop <= 0)
        {
            await DisplayAlertAsync("店铺会员码", "店铺编号无效。", "确定");
            return;
        }
        try
        {
            var member = await _viewModel.GetMemberAsync(shop);
            var png = QRCoder.PngByteQRCodeHelper.GetQRCode(member.MemberCode, QRCoder.QRCodeGenerator.ECCLevel.M, 6);
            var panel = new VerticalStackLayout { Padding = 24, Spacing = 12 };
            var page = new ContentPage { Title = "店铺会员码", Content = panel };
            panel.Children.Add(new Label { Text = "请向本店收银员出示会员码", FontSize = 22, FontAttributes = FontAttributes.Bold });
            panel.Children.Add(new Image { Source = ImageSource.FromStream(() => new MemoryStream(png)),
                WidthRequest = 220, HeightRequest = 220, HorizontalOptions = LayoutOptions.Center });
            panel.Children.Add(new Label { Text = member.MemberCode, HorizontalTextAlignment = TextAlignment.Center });
            panel.Children.Add(new Label { Text = member.Balance < 0 ? $"积分欠额 {-member.Balance}，新赚积分会优先抵扣" : $"本店积分 {member.Balance}", HorizontalTextAlignment = TextAlignment.Center });
            var copy = PosButton("复制会员码");
            copy.Clicked += async (_, _) => await Clipboard.Default.SetTextAsync(member.MemberCode);
            panel.Children.Add(copy);
            var close = PosButton("返回我的订单");
            close.Clicked += async (_, _) => await Navigation.PopModalAsync();
            panel.Children.Add(close);
            await Navigation.PushModalAsync(page);
        }
        catch (Exception error) { await DisplayAlertAsync("店铺会员码", error.Message, "确定"); }
    }

    private async void OnPosOrderClicked(object sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: PosCustomerOrderRow order }) return;
        try
        {
            var detail = await _viewModel.ReadPosAsync(order);
            var page = new ContentPage { Title = "线下订单详情" };
            var body = new VerticalStackLayout { Padding = 24, Spacing = 12 };
            var close = PosButton("返回我的订单");
            close.Clicked += async (_, _) => await Navigation.PopModalAsync();
            body.Children.Add(close);
            var current = detail.Order;
            var payment = current.Method switch { "Cash" => "现金", "BankCard" => "银行卡", _ => "扫码" };
            var status = current.PaymentStatus switch { "Refunded" => "已退款", "PartiallyRefunded" => "部分退款", _ => "已支付" };
            body.Children.Add(new Label { Text = $"线下 · {current.ShopName}", FontAttributes = FontAttributes.Bold, FontSize = 22 });
            body.Children.Add(new Label { Text = $"{current.ReceiptNumber}\n成交 {current.CreatedOnUtc.ToLocalTime():yyyy-MM-dd HH:mm}\n"
                + $"实付 {current.Amount:0.00} · {payment} · {status} · 已退 {current.RefundedAmount:0.00}\n"
                + $"收银员 {detail.Cashier:D} · 班次 #{detail.ShiftId}", AutomationId = "PosCustomerDetail" });
            foreach (var item in detail.Items)
            {
                body.Children.Add(new Label { Text = $"{item.ProductName} × {item.Quantity:0.####} · 单价 {item.UnitPrice:0.00} · {item.Amount:0.00}" });
                if (item.ProductId is { } product && current.PaymentStatus != "Refunded")
                {
                    var review = PosButton("评价商品");
                    review.AutomationId = "PosCustomerReview";
                    review.Clicked += async (_, _) =>
                    {
                        var comment = await page.DisplayPromptAsync("评价商品", item.ProductName, maxLength: 2000);
                        if (string.IsNullOrWhiteSpace(comment)) return;
                        try
                        {
                            await _viewModel.ReviewPosAsync(current, product, comment, null);
                            await page.DisplayAlertAsync("评价商品", "评价已保存。", "确定");
                        }
                        catch (Exception error) { await page.DisplayAlertAsync("评价商品", error.Message, "确定"); }
                    };
                    body.Children.Add(review);
                }
            }
            page.Content = new ScrollView { Content = body };
            await Navigation.PushModalAsync(page);
        }
        catch (Exception error) { await DisplayAlertAsync("线下订单", error.Message, "确定"); }
    }

    private Button PosButton(string title) =>
        new() { Text = title, Style = (Style)Resources["PosOrderButton"], HorizontalOptions = LayoutOptions.Start };

    protected override void OnDisappearing()
    {
        _claimScanner?.Close();
        base.OnDisappearing();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        if (_viewModel.IsInitialized)
        {
            _viewModel.RefreshCommand.Execute(null);
        }
    }
}
