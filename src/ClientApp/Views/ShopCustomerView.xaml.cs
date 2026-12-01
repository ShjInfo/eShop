namespace eShop.ClientApp.Views;

public partial class ShopCustomerView : ContentView
{
    public ShopCustomerView(ShopCustomerViewModel viewModel,Func<Task> openMember=null)
    {
        BindingContext = viewModel;
        InitializeComponent();
        var original=(ScrollView)Content;
        var stack=(VerticalStackLayout)original.Content;
        var blocks=stack.Children.Cast<View>().ToArray();
        stack.Children.Clear();original.Content=null;
        var header=new VerticalStackLayout {Spacing=8,Margin=new Thickness(12,8,12,0),Children={blocks[1],blocks[2]}};
        var memberButton=new Button{Text="会员付款码",FontSize=13,MinimumHeightRequest=44,AutomationId="ShopCustomerMemberOpen"};
        memberButton.Clicked+=async(_,_)=>{if(openMember is not null)await openMember();};
        Content=new ProfileNavigationHost("我的",[
            new("identity","个人资料","\uf2bd",blocks[0]),
            new("member","会员付款码","\uf029",memberButton),
            new("orders","我的订单","\uf03a",blocks[4],OrdersExpander),
            new("points","我的积分","\uf005",PointsEntry()),
            new("wallet","券包","\uf555",blocks[5],WalletExpander),
            new("security","账户与安全","\uf023",DeviceEntry())
        ],header);
    }
    private void IncreaseCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).IncreaseCartCommand.Execute(((BindableObject)sender).BindingContext);
    private static View PointsEntry(){var balance=new Label{FontSize=14,FontAttributes=FontAttributes.Bold};balance.SetBinding(Label.TextProperty,new Binding(nameof(ShopCustomerViewModel.PointsBalance),stringFormat:"{0} 分"));var hint=new Label{FontSize=12,LineBreakMode=LineBreakMode.WordWrap};hint.SetBinding(Label.TextProperty,nameof(ShopCustomerViewModel.PointsMessage));return new VerticalStackLayout{Spacing=8,Children={balance,hint}};}
    private static View DeviceEntry()
    {
        var open=new Button {Text="登录设备",FontSize=14,HorizontalOptions=LayoutOptions.Start,MinimumHeightRequest=44};
        open.Clicked+=async(_,_)=>await Shell.Current.GoToAsync("AccountDevices");
        return new VerticalStackLayout {Spacing=10,Children={new Label {Text="管理本人账号的登录设备。此设置适用于账号，不改变当前店铺。",FontSize=13},open}};
    }
    private void DecreaseCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).DecreaseCartCommand.Execute(((BindableObject)sender).BindingContext);
    private void RemoveCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).RemoveCartCommand.Execute(((BindableObject)sender).BindingContext);
}
