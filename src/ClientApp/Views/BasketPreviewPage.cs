using eShop.ClientApp.Services.Basket;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views;

public sealed class BasketPreviewPage : ContentPage
{
    private static bool _opening;
    internal static async Task ShowAsync()
    {
        var shell=Shell.Current;
        if(_opening||shell.Navigation.ModalStack.OfType<BasketPreviewPage>().Any())return;
        _opening=true;
        try
        {
            var services=shell.Handler.MauiContext.Services;
            var customers=services.GetRequiredService<CustomerContext>();
            var shops=services.GetRequiredService<IShopContext>();
            var reader=new BasketPreviewReader(services.GetRequiredService<Services.AppEnvironment.IAppEnvironmentService>(),
                services.GetRequiredService<IStoreCommerceService>(),customers,shops);
            await shell.Navigation.PushModalAsync(new BasketPreviewPage(reader,customers,shops),false);
        }
        finally{_opening=false;}
    }
    private readonly BasketPreviewReader _reader;
    private readonly CustomerContext _customers;
    private readonly IShopContext _shops;
    private readonly CustomerContext.Scope _customer;
    private readonly int? _shopId;
    private readonly VerticalStackLayout _items=new(){Spacing=10};
    private readonly Label _status=new(){Text="正在读取购物车…",FontSize=12};
    private readonly Label _total=new(){FontSize=14,FontAttributes=FontAttributes.Bold};
    private readonly CancellationTokenSource _lifetime=new(TimeSpan.FromSeconds(15));
    private bool _closing;

    public BasketPreviewPage(BasketPreviewReader reader,CustomerContext customers,IShopContext shops)
    {
        _reader=reader;_customers=customers;_shops=shops;
        _customer=customers.Current.Scope;_shopId=shops.CurrentShopId;
        Title="购物车预览";
        var close=new Button {Text="×",FontSize=20,WidthRequest=44,HeightRequest=44,BackgroundColor=Colors.Transparent,TextColor=Colors.Gray};
        close.Clicked+=async(_,_)=>await DismissAsync();
        SemanticProperties.SetDescription(close,"关闭购物车预览");
        var heading=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto)]};
        heading.Add(new Label {Text=shops.CurrentShop is {} shop?shop.Name+" · 购物车":"购物车",FontSize=16,VerticalTextAlignment=TextAlignment.Center,LineBreakMode=LineBreakMode.TailTruncation});
        heading.Add(close,2,0);
        var more=new Button {Text="…",FontSize=18,HeightRequest=44,WidthRequest=44,Padding=0,BackgroundColor=Colors.Transparent,TextColor=Colors.Gray,AutomationId="BasketPreviewMore"};
        heading.Add(more,1,0);
        ToolTipProperties.SetText(more,"查看完整购物车");SemanticProperties.SetDescription(more,"到我的查看完整购物车");
        more.Clicked+=async(_,_)=>
        {
            if(!Current()) {await DismissAsync();return;}
            await DismissAsync();
            if(Current())await Shell.Current.GoToAsync("//Main/Profile",new ShellNavigationQueryParameters{{"section","cart"}});
        };
        var footer=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=12};
        footer.Add(_total);
        var body=new VerticalStackLayout {Spacing=12,Children={heading,new ScrollView{Content=_items,MaximumHeightRequest=260},_status,footer,
            new Label{Text="金额以结算核对为准。",FontSize=11,TextColor=Colors.Gray}}};
        var panel=new Border {Content=body,Padding=16,Stroke=Color.FromArgb("#DFE7E2"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=14},
            HorizontalOptions=LayoutOptions.End,VerticalOptions=LayoutOptions.Start,Margin=new Thickness(16,16),BackgroundColor=Colors.White};
        var backdrop=new BoxView {Color=Color.FromArgb("#55000000")};
        var tap=new TapGestureRecognizer();tap.Tapped+=async(_,_)=>await DismissAsync();backdrop.GestureRecognizers.Add(tap);
        Content=new Grid{Children={backdrop,panel}};BackgroundColor=Colors.Transparent;
        SizeChanged+=(_,_)=>{panel.WidthRequest=Math.Max(0,Math.Min(420,Width-32));};
    }
    private bool Current()=>_customers.IsCurrent(_customer)&&_shops.CurrentShopId==_shopId;
    protected override async void OnAppearing()
    {
        base.OnAppearing();_customers.Changed+=ContextChanged;_shops.ShopChanged+=ShopChanged;
        try
        {
            var snapshot=await _reader.ReadAsync(_lifetime.Token);
            if(!Current()||_closing)return;
            foreach(var row in snapshot.Rows)
            {
                var line=new Grid {ColumnDefinitions=[new(new GridLength(44)),new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=10};
                line.Add(new Image{Source=string.IsNullOrWhiteSpace(row.Picture)?"noimage.png":row.Picture,WidthRequest=44,HeightRequest=44,Aspect=Aspect.AspectFit});
                line.Add(new VerticalStackLayout {Spacing=4,Children={new Label {Text=row.Name,FontSize=13,MaxLines=1,LineBreakMode=LineBreakMode.TailTruncation},
                    new Label{Text=$"{row.Quantity}{(row.IsBundle?"组":"件")}",FontSize=12,TextColor=Colors.Gray}}},1,0);
                line.Add(new Label {Text=CurrencyDisplayState.Current.Format(row.Amount,snapshot.Currency),FontSize=13,VerticalTextAlignment=TextAlignment.Center},2,0);
                _items.Add(line);
            }
            _status.Text=!snapshot.Customer.IsAuthenticated?"登录后查看购物车。":snapshot.LineCount==0?"购物车为空。":
                $"单品 {snapshot.Singles} 件 · 组合 {snapshot.Bundles} 组 · 实物共 {snapshot.PhysicalCount} 件"+
                (snapshot.LineCount>3?$"\n已显示 3 / {snapshot.LineCount} 项，点击 … 查看全部。":"");
            _total.Text="合计 "+CurrencyDisplayState.Current.Format(snapshot.Total,snapshot.Currency);
        }
        catch(OperationCanceledException){if(Current()&&!_closing)_status.Text="读取超时，请重新打开重试。";}
        catch(Exception){if(Current()&&!_closing)_status.Text="暂时无法读取，点击 … 到购物车重试。";}
    }
    private void ContextChanged(){if(!Current())Dispatcher.Dispatch(async()=>await DismissAsync());}
    private void ShopChanged(object sender,EventArgs e)=>ContextChanged();
    public async Task DismissAsync()
    {
        if(_closing)return;_closing=true;_lifetime.Cancel();
        if(Navigation.ModalStack.LastOrDefault()==this)await Navigation.PopModalAsync(false);
    }
    protected override void OnDisappearing()
    {
        _customers.Changed-=ContextChanged;_shops.ShopChanged-=ShopChanged;_lifetime.Cancel();
        _items.Clear();_total.Text="";base.OnDisappearing();
    }
}
