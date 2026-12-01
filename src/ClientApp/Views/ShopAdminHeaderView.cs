using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

// The management workspace selects the header's shop. Merely displaying it never switches the customer's browsing shop.
internal sealed class ShopAdminHeaderView : ContentView
{
    private readonly ContentPage _owner;
    private readonly Func<int?> _shopId;
    private readonly Func<Task<bool>> _mayLeave;
    private readonly Label _name=new() {Text="店铺经营",FontSize=16,FontAttributes=FontAttributes.Bold,LineBreakMode=LineBreakMode.TailTruncation,VerticalOptions=LayoutOptions.Center,AutomationId="AdminShopName"};
    private readonly ShopBrandView _brand=new() {AutomationId="AdminShopLogo"};
    private readonly Label _user=new() {FontSize=13,MaximumWidthRequest=120,LineBreakMode=LineBreakMode.TailTruncation,VerticalOptions=LayoutOptions.Center,AutomationId="AdminCustomerName"};
    private readonly ImageButton _cart;
    private readonly PrivateMessageHeaderView _messages;
    private readonly Button _exit;
    private readonly Label _cartCount=Badge();
    private CustomerContext _customers;
    private CustomerContext.Scope _scope;
    private ShopOperationsTarget _target;
    private CancellationTokenSource _request;
    private long _version;
    private bool _active,_navigating;
    internal string ShopDisplayName=>_target?.Name??_name.Text;
    private IServiceProvider Services=>_owner.Handler?.MauiContext?.Services??Application.Current?.Handler?.MauiContext?.Services;

    internal ShopAdminHeaderView(ContentPage owner,Func<int?> shopId,Func<Task<bool>> mayLeave)
    {
        _owner=owner;_shopId=shopId;_mayLeave=mayLeave;
        HorizontalOptions=LayoutOptions.Fill;MinimumHeightRequest=48;
        var grid=new Grid {Padding=new Thickness(8,0),ColumnSpacing=8,ColumnDefinitions={new(GridLength.Auto),new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto),new(GridLength.Auto)}};
        var compact=DeviceInfo.Idiom!=DeviceIdiom.Desktop;
        _user.MaximumWidthRequest=compact?72:120;
        _brand.IsVisible=false;
        grid.Add(_brand,0,0);
        grid.Add(_name,1,0);grid.Add(_user,2,0);
        _cart=Icon("title_cart_outline.png","当前账号在本店的购物车","AdminShopCart");
        _messages=new PrivateMessageHeaderView {AutomationId="AdminPrivateMessages"};
        grid.Add(WithBadge(_cart,_cartCount),3,0);grid.Add(_messages,4,0);
        _exit=new Button {Text="退店",AutomationId="AdminExitShop",BackgroundColor=Colors.Transparent,BorderWidth=0,Padding=new Thickness(6,0),FontSize=14,MinimumHeightRequest=40};
        _exit.SetAppThemeColor(Button.TextColorProperty,Colors.Black,Colors.White);
        ToolTipProperties.SetText(_exit,"退出当前店铺，回到平台页面，保留登录");
        grid.Add(_exit,5,0);Content=grid;
        foreach(var label in new[]{_name,_user})label.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb("#172B3A"),Colors.White);
        _cart.Clicked+=async(_,_)=>await NavigateAsync("Basket",true);
        _messages.Clicked+=async(_,_)=>await NavigateAsync("Notifications",false);
        _exit.Clicked+=async(_,_)=>await ExitAsync();
        UpdateAccount();
    }
    private static ImageButton Icon(string source,string description,string id)
    {
        var button=new ImageButton {Source=source,BackgroundColor=Colors.Transparent,WidthRequest=40,HeightRequest=40,Padding=8,AutomationId=id};
        SemanticProperties.SetDescription(button,description);ToolTipProperties.SetText(button,description);return button;
    }
    private static Label Badge()=>new() {FontSize=10,TextColor=Colors.White,BackgroundColor=Color.FromArgb("#155E63"),Padding=new Thickness(4,1),HorizontalOptions=LayoutOptions.End,VerticalOptions=LayoutOptions.Start,IsVisible=false,InputTransparent=true};
    private static Grid WithBadge(View icon,Label badge)=>new() {VerticalOptions=LayoutOptions.Center,Children={icon,badge}};
    private bool Current(long version,CustomerContext.Scope scope)=>_active&&version==_version&&_customers?.IsCurrent(scope)==true;
    internal async Task ActivateAsync()
    {
        if(!_active)
        {
            _customers=Services?.GetService<CustomerContext>();_active=true;
            if(_customers is not null)_customers.Changed+=AccountChanged;
        }
        await RefreshAsync();
    }
    internal void Deactivate()
    {
        _active=false;++_version;_request?.Cancel();
        if(_customers is not null)_customers.Changed-=AccountChanged;
        _scope=null;_target=null;UpdateAccount();
    }
    internal async Task RefreshAsync()
    {
        if(!_active||_customers is null)return;
        _request?.Cancel();_request?.Dispose();_request=new(TimeSpan.FromSeconds(15));var ct=_request.Token;
        var version=++_version;var scope=_customers.Current.Scope;_scope=scope;_target=null;
        _name.Text="正在读取本店…";_name.IsVisible=true;_brand.IsVisible=false;_brand.Logo=null;UpdateAccount();
        try
        {
            var registration=Services.GetRequiredService<ShopRegistrationService>();
            var directory=await registration.GetOperationsDirectoryAsync(ct);
            if(!Current(version,scope))return;
            var shop=ShopWorkspaceSelection.Resolve(directory,_shopId()).Selected;
            if(shop is null){_name.Text="未进入经营店铺";return;}
            _target=new(shop.Id,shop.Name,false);_name.Text=shop.Name;
            _brand.ShopName=shop.Name;
            ToolTipProperties.SetText(_name,shop.Name);UpdateAccount();
            await Task.WhenAll(ReadLogo(),ReadCart(),ReadUnread());
            async Task ReadUnread()
            {
                if(!scope.IsAuthenticated)return;
                try
                {
                    var unread=await Services.GetRequiredService<IPlatformMessageService>().GetUnreadMessageCountAsync(ct);
                    if(Current(version,scope))_customers.TrySetUnreadCount(scope,unread.Count);
                }
                catch(OperationCanceledException) { }
                catch(Exception error){System.Diagnostics.Debug.WriteLine($"Management messages unavailable: {error.GetType().Name}");}
            }
            async Task ReadLogo()
            {
                try
                {
                    var storefront=await registration.ReadStorefrontAsync(shop.Id,false,ct);
                    if(!Current(version,scope))return;
                    if(storefront.LogoKey is {} key&&Uri.TryCreate(registration.StorefrontImageUrl(shop.Id,key),UriKind.Absolute,out var uri))
                    {
                        _brand.Logo=new UriImageSource {Uri=uri,CachingEnabled=true,CacheValidity=TimeSpan.FromMinutes(5)};
                        _brand.IsVisible=true;_name.IsVisible=false;
                        ToolTipProperties.SetText(_brand,shop.Name);
                    }
                }
                catch(OperationCanceledException) { }
                catch(Exception error){System.Diagnostics.Debug.WriteLine($"Management logo unavailable: {error.GetType().Name}");}
            }
            async Task ReadCart()
            {
                if(!scope.IsAuthenticated)return;
                try
                {
                    var cart=await Services.GetRequiredService<IStoreCommerceService>().GetStoreCartAsync(shop.Id,ct);
                    if(Current(version,scope))_customers.TrySetBasketCount(scope,shop.Id,cart.Items.Sum(l=>l.Quantity));
                }
                catch(OperationCanceledException) { }
                catch(Exception error){System.Diagnostics.Debug.WriteLine($"Management cart unavailable: {error.GetType().Name}");}
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception error)
        {if(Current(version,scope))_name.Text="本店信息暂不可用";System.Diagnostics.Debug.WriteLine($"Management header unavailable: {error.GetType().Name}");}
        finally{if(Current(version,scope))UpdateAccount();}
    }
    private void AccountChanged()
    {
        if(Dispatcher.IsDispatchRequired)Dispatcher.Dispatch(UpdateAccount);else UpdateAccount();
    }
    private void UpdateAccount()
    {
        var current=_customers?.Current;
        var valid=_active&&_scope is not null&&_customers?.IsCurrent(_scope)==true&&current?.Scope.IsAuthenticated==true;
        _user.Text=current?.Name??"";ToolTipProperties.SetText(_user,_user.Text);
        _cart.IsEnabled=valid&&_target is not null;_messages.IsEnabled=valid;_exit.IsEnabled=_active&&!_navigating;
        var count=valid&&_target is {} target?_customers.GetBasketCount(target.Id):0;
        _cartCount.Text=count>99?"...":count.ToString();_cartCount.IsVisible=count>0;
        _messages.UnreadCount=valid?current.UnreadCount:0;
    }
    private async Task NavigateAsync(string route,bool basket)
    {
        var target=_target;var scope=_scope;
        if(_navigating||scope is null||!scope.IsAuthenticated||_customers?.IsCurrent(scope)!=true||(basket&&target is null))return;
        _navigating=true;
        try
        {
            if(!await _mayLeave()||_customers.IsCurrent(scope)!=true||target!=_target)return;
            if(basket)
            {
                var shops=Services.GetRequiredService<IShopContext>();
                if(shops.CurrentShopId!=target.Id)await shops.SetShopAsync(target.Id);
                if(_customers.IsCurrent(scope)&&target==_target)
                    await eShop.ClientApp.Services.Basket.CustomerCartNavigation.OpenAsync(Services.GetRequiredService<INavigationService>());
                return;
            }
            if(route=="Notifications") {await MessagePreviewPage.ShowAsync();return;}
            await Services.GetRequiredService<INavigationService>().NavigateToAsync(route,basket?new Dictionary<string,object>{{"shopId",target.Id}}:null);
            // The workspace has no back arrow; its secondary cart/message pages still need their own way back.
            if(Shell.Current?.CurrentPage is {} destination&&destination!=_owner)
                Shell.SetBackButtonBehavior(destination,new BackButtonBehavior {IsVisible=true,IsEnabled=true});
        }
        catch(Exception error){System.Diagnostics.Debug.WriteLine($"Management navigation unavailable: {error.GetType().Name}");await _owner.DisplayAlertAsync("暂时无法打开","请稍后重试，当前录入仍保留在本页。","知道了");}
        finally{_navigating=false;UpdateAccount();}
    }
    private async Task ExitAsync()
    {
        if(_navigating)return;_navigating=true;
        var scope=_customers?.Current.Scope;
        try
        {
            if(!await _mayLeave()||(scope is not null&&_customers?.IsCurrent(scope)!=true))return;
            Services?.GetService<IShopContext>()?.ClearShop();
            await Services.GetRequiredService<INavigationService>().NavigateToAsync("//Main/Catalog");
        }
        catch(Exception error){System.Diagnostics.Debug.WriteLine($"Management exit unavailable: {error.GetType().Name}");await _owner.DisplayAlertAsync("暂时无法退出店铺","请稍后重试。","知道了");}
        finally{_navigating=false;UpdateAccount();}
    }
}
