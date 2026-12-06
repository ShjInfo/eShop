namespace eShop.ClientApp.Views;

public sealed partial class ShopPosView
{
    private static bool IsMobilePos=>OperatingSystem.IsAndroid()||OperatingSystem.IsIOS();
    private View _mobileSearch,_mobileProducts,_mobileCart;
    private Button _mobileProductTab,_mobileCartTab;
    private bool _mobileShowingCart;

    private View BuildMobileSaleWorkspace(Grid search,Grid products,View cartHeading,View members,View assistance)
    {
        foreach(var view in new View[]{search,products,_total,_posDue,_posPay,_posPaymentState,_customerCheckoutPanel})DetachPosView(view);
        _mobileSearch=search;_mobileProducts=PosPanel(products);
        _mobileProducts.VerticalOptions=LayoutOptions.Fill;
        _scanStatus.MaxLines=2;_scanStatus.LineBreakMode=LineBreakMode.TailTruncation;
        _posProductTiles.SizeChanged-=OnMobileProductSizeChanged;_posProductTiles.SizeChanged+=OnMobileProductSizeChanged;
        var cartItems=new ContentView {Content=_cartPanel};_checkoutCart=cartItems;
        var cart=new VerticalStackLayout {Spacing=8,Children={cartHeading,members,assistance,cartItems,_customerCheckoutPanel}};
        _mobileCart=PosPanel(new ScrollView {Content=cart,AutomationId="PosMobileCartScroll",MinimumHeightRequest=0});
        _mobileCart.VerticalOptions=LayoutOptions.Fill;
        if(_completeCustomerCheckout is not null)DetachPosView(_completeCustomerCheckout);
        _mobileProductTab=Action("选商品","PosMobileProducts",_=>{ShowMobileSalePane(false);return Task.CompletedTask;});
        _mobileCartTab=Action("本单 · 0","PosMobileCart",_=>{ShowMobileSalePane(true);return Task.CompletedTask;});
        foreach(var tab in new[]{_mobileProductTab,_mobileCartTab}){tab.MinimumHeightRequest=40;tab.Padding=new Thickness(8,4);tab.Margin=0;}
        var panes=new Grid {ColumnSpacing=6,ColumnDefinitions=[new(GridLength.Star),new(GridLength.Star)]};panes.Add(_mobileProductTab);panes.Add(_mobileCartTab,1);
        var body=new Grid {MinimumHeightRequest=0};body.Add(_mobileProducts);body.Add(_mobileCart);
        _total.FontSize=12;_total.MaxLines=2;
        var amount=new VerticalStackLayout {Spacing=0,VerticalOptions=LayoutOptions.Center,Children={new Label{Text="应收",FontSize=12},_posDue}};
        var primary=new Grid();primary.Add(_posPay);
        if(_completeCustomerCheckout is not null){_completeCustomerCheckout.SetDynamicResource(BackgroundColorProperty,"PrimaryColor");_completeCustomerCheckout.SetDynamicResource(Button.TextColorProperty,"OnPrimaryColor");_completeCustomerCheckout.MinimumHeightRequest=48;primary.Add(_completeCustomerCheckout);}
        _posPay.MinimumHeightRequest=48;
        var payment=new Grid {ColumnSpacing=10,ColumnDefinitions=[new(new GridLength(2,GridUnitType.Star)),new(new GridLength(3,GridUnitType.Star))]};payment.Add(amount);payment.Add(primary,1);
        _posPaymentState.MaxLines=2;_posPaymentState.LineBreakMode=LineBreakMode.TailTruncation;
        var footer=new VerticalStackLayout {Spacing=4,Children={_total,payment,_posPaymentState}};
        var workspace=new Grid {RowSpacing=6,RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto)]};
        workspace.Add(search);workspace.Add(panes,0,1);workspace.Add(body,0,2);workspace.Add(PosPanel(footer),0,3);
        ShowMobileSalePane(HasCustomerCheckout||_cart.Count>0);
        return workspace;
    }

    private void ShowMobileSalePane(bool cart)
    {
        _mobileShowingCart=cart;if(_mobileCart is null)return;
        _mobileCart.IsVisible=cart;_mobileProducts.IsVisible=!cart;
        foreach(var (button,selected) in new[]{(_mobileProductTab,!cart),(_mobileCartTab,cart)})
        {button.SetDynamicResource(BackgroundColorProperty,selected?"PrimaryTintColor":"Surface2Color");button.SetDynamicResource(Button.TextColorProperty,"Ink2Color");}
    }

    private void RefreshMobileCheckout(decimal units)
    {
        if(_mobileCartTab is null)return;
        _mobileCartTab.Text=$"本单 · {units:0.####}";_mobileProductTab.IsEnabled=!HasCustomerCheckout;
        if(_mobileSearch is not null)_mobileSearch.IsEnabled=!HasCustomerCheckout;
        if(_checkoutMembers is not null)_checkoutMembers.IsVisible=!HasCustomerCheckout;
        if(_checkoutClear is not null)_checkoutClear.IsVisible=!HasCustomerCheckout;
        ShowMobileSalePane(HasCustomerCheckout||_mobileShowingCart);
    }

    private void OnMobileProductSizeChanged(object sender,EventArgs args)=>ResizeMobileProductTiles();
    private void ResizeMobileProductTiles()
    {
        if(_posProductTiles.Width<=0)return;
        var columns=_posProductTiles.Width>=260?2:1;
        var width=Math.Max(100,(_posProductTiles.Width-columns*8)/columns);
        foreach(var child in _posProductTiles.Children.OfType<Button>())child.WidthRequest=width;
    }
}
