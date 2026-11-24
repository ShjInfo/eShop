namespace eShop.ClientApp.Views;

public partial class ShopCustomerView : ContentView
{
    public ShopCustomerView(ShopCustomerViewModel viewModel)
    {
        BindingContext = viewModel;
        InitializeComponent();
        var original=(ScrollView)Content;
        var stack=(VerticalStackLayout)original.Content;
        var blocks=stack.Children.Cast<View>().ToArray();
        stack.Children.Clear();original.Content=null;
        var header=new VerticalStackLayout {Spacing=8,Margin=new Thickness(12,8,12,0),Children={blocks[1],blocks[2]}};
        Content=new ProfileNavigationHost("我的",[
            new("identity","个人资料","\uf2bd",blocks[0]),
            new("cart","购物车","\uf07a",blocks[3],CartExpander),
            new("orders","我的订单","\uf03a",blocks[4],OrdersExpander),
            new("wallet","券包","\uf555",blocks[5],WalletExpander),
            new("security","账户与安全","\uf023",DeviceEntry())
        ],header);
    }
    internal void ShowCart()=>((ProfileNavigationHost)Content).Select("cart");
    private void IncreaseCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).IncreaseCartCommand.Execute(((BindableObject)sender).BindingContext);
    private static View DeviceEntry()
    {
        var open=new Button {Text="登录设备",FontSize=14,HorizontalOptions=LayoutOptions.Start,MinimumHeightRequest=44};
        open.Clicked+=async(_,_)=>await Shell.Current.GoToAsync("AccountDevices");
        return new VerticalStackLayout {Spacing=10,Children={new Label {Text="管理本人账号的登录设备。此设置适用于账号，不改变当前店铺。",FontSize=13},open}};
    }
    private void DecreaseCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).DecreaseCartCommand.Execute(((BindableObject)sender).BindingContext);
    private void RemoveCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).RemoveCartCommand.Execute(((BindableObject)sender).BindingContext);
}
