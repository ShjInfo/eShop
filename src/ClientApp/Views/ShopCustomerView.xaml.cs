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
        Content=new ProfileNavigationHost("本店我的",[
            new("identity","我在本店","\uf2bd",blocks[0]),
            new("cart","本店购物车","\uf07a",blocks[3],CartExpander),
            new("orders","本店订单","\uf03a",blocks[4],OrdersExpander),
            new("wallet","本店券包","\uf555",blocks[5],WalletExpander)
        ],header);
    }
    private void IncreaseCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).IncreaseCartCommand.Execute(((BindableObject)sender).BindingContext);
    private void DecreaseCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).DecreaseCartCommand.Execute(((BindableObject)sender).BindingContext);
    private void RemoveCartClicked(object sender, EventArgs e) => ((ShopCustomerViewModel)BindingContext).RemoveCartCommand.Execute(((BindableObject)sender).BindingContext);
}
