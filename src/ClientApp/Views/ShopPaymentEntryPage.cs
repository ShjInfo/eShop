using eShop.ClientApp.Services.Pos;

namespace eShop.ClientApp.Views;

// Public shop locator only: contains no customer, amount, account or payment credentials.
public sealed class ShopPaymentEntryPage:ContentPage
{
    public ShopPaymentEntryPage(int shopId,string shopName)
    {
        PageContextHeader.SetOperationsShop(this,shopId);
        Shell.SetNavBarIsVisible(this,false);NavigationPage.SetHasNavigationBar(this,false);
        var code=ShopPaymentEntryCode.Create(shopId);
        var bytes=QRCoder.PngByteQRCodeHelper.GetQRCode(code,QRCoder.QRCodeGenerator.ECCLevel.M,8);
        var close=new Button{Text="关闭",FontSize=13,AutomationId="ShopPaymentEntryClose"};
        close.Clicked+=async(_,_)=>await Navigation.PopModalAsync();
        var copy=new Button{Text="复制入口码",FontSize=13,AutomationId="ShopPaymentEntryCopy"};
        copy.Clicked+=async(_,_)=>await Clipboard.Default.SetTextAsync(code);
        Content=new ScrollView{Content=new VerticalStackLayout{Padding=24,Spacing=16,MaximumWidthRequest=640,HorizontalOptions=LayoutOptions.Fill,Children={
            BusinessPageTypography.Title("本店付款入口码"),BusinessPageTypography.Section(shopName),
            new Image{WidthRequest=240,HeightRequest=240,HorizontalOptions=LayoutOptions.Center,Source=ImageSource.FromStream(()=>new MemoryStream(bytes))},
            BusinessPageTypography.Body("客户打开街商汇“会员付款码”，点击“扫店铺码”，自动识别本店并查看自己的待付款清单。"),
            new Label{Text="此码只识别店铺，不含金额，扫码不会扣款。不是微信或支付宝收款码。",FontSize=12},copy,close}}};
    }
}
