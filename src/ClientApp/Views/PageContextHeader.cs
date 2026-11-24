using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views;

// The top bar identifies the customer and shop/platform context; page navigation lives in the task body.
internal static class PageContextHeader
{
    private static Application _application;
    private static readonly BindableProperty CustomProperty=BindableProperty.CreateAttached("Custom",typeof(bool),typeof(PageContextHeader),false);
    private static readonly BindableProperty CollapsedProperty=BindableProperty.CreateAttached("Collapsed",typeof(bool),typeof(PageContextHeader),false);
    private static readonly BindableProperty HeaderProperty=BindableProperty.CreateAttached("Header",typeof(View),typeof(PageContextHeader),null);
    private static readonly BindableProperty BodyProperty=BindableProperty.CreateAttached("Body",typeof(View),typeof(PageContextHeader),null);
    private static readonly BindableProperty ActiveProperty=BindableProperty.CreateAttached("Active",typeof(bool),typeof(PageContextHeader),false);
    private static readonly BindableProperty ShopProperty=BindableProperty.CreateAttached("OperationsShop",typeof(int?),typeof(PageContextHeader),null);

    internal static void Enable(Application application)
    {
        if(application is null||_application==application)return;
        if(_application is not null)_application.PageAppearing-=PageAppearing;
        _application=application;application.PageAppearing+=PageAppearing;
    }
    private static void PageAppearing(object sender,Page page)
    {
        if(page is ContentPage content&&content.GetType().Namespace?.StartsWith("eShop.ClientApp.Views",StringComparison.Ordinal)==true)
            Ensure(content);
    }
    internal static void SetCustom(ContentPage page)
    {
        page.ClearValue(HeaderProperty);
        page.SetValue(CustomProperty,true);
    }
    internal static ShopAdminHeaderView Operations(ContentPage page,Func<int?> shop,Func<Task<bool>> mayLeave)
    {
        SetCustom(page);
        var header=new ShopAdminHeaderView(page,shop,mayLeave);
        SetShellHeader(page,header);return header;
    }
    internal static CustomerHeaderView Customer(ContentPage page)
    {
        SetCustom(page);
        var header=new CustomerHeaderView();
        SetShellHeader(page,header);return header;
    }
    private static void SetShellHeader(ContentPage page,View header)
    {
        Shell.SetTitleView(page,header);Shell.SetNavBarIsVisible(page,true);Shell.SetNavBarHasShadow(page,false);
        Shell.SetBackButtonBehavior(page,new BackButtonBehavior {IsVisible=false,IsEnabled=false});
    }
    internal static void SetCollapsed(ContentPage page,bool value)=>page.SetValue(CollapsedProperty,value);
    internal static void SetOperationsShop(ContentPage page,int? shopId)
    {
        if(Equals(page.GetValue(ShopProperty),shopId))return;
        if(page.GetValue(HeaderProperty) is ShopAdminHeaderView previous)previous.Deactivate();
        page.ClearValue(HeaderProperty);page.SetValue(ActiveProperty,false);
        page.SetValue(ShopProperty,shopId);
    }
    internal static View Body(ContentPage page)=>page.GetValue(BodyProperty) as View??page.Content;
    internal static bool IsTransient(ContentPage page)=>page is LoginView or RegistrationView or BasketPreviewPage or MessagePreviewPage or RegionPickerPage or ShopCategorySelectionView or CatalogItemView
        ||page.GetType().Namespace?.Contains(".Development",StringComparison.Ordinal)==true;

    internal static bool Ensure(ContentPage page,Func<View> createHeader=null,bool? modal=null)
    {
        if(IsTransient(page)||(bool)page.GetValue(CustomProperty)||(bool)page.GetValue(CollapsedProperty))return false;
        var header=page.GetValue(HeaderProperty) as View??Shell.GetTitleView(page) as CustomerHeaderView;
        if(header is null)
        {
            if(createHeader is not null)header=createHeader();
            else
            {
                // Business code provides its shop explicitly; never infer context from another page's title or UI.
                header=page.GetValue(ShopProperty) is int shop
                    ?new ShopAdminHeaderView(page,()=>shop,()=>Task.FromResult(true))
                    :null;
                if(header is ShopAdminHeaderView operations)
                    page.Disappearing+=(_,_)=>{page.SetValue(ActiveProperty,false);operations.Deactivate();};
                else
                {
                    var services=page.Handler?.MauiContext?.Services??Application.Current?.Handler?.MauiContext?.Services;
                    var customer=services?.GetService<CatalogViewModel>();
                    if(customer is null)return false;
                    header=new CustomerHeaderView {BindingContext=customer};
                    if(!customer.HasStartupHeader)_=RefreshAsync(customer);
                }
            }
        }
        page.SetValue(HeaderProperty,header);
        if(header is ShopAdminHeaderView shopHeader&&!(bool)page.GetValue(ActiveProperty))
        {page.SetValue(ActiveProperty,true);_=ActivateAsync(shopHeader);}
        Shell.SetNavBarHasShadow(page,false);
        Shell.SetBackButtonBehavior(page,new BackButtonBehavior {IsVisible=false,IsEnabled=false});
        var inline=modal??page.Navigation.ModalStack.Contains(page);
        if(inline)
        {
            Shell.SetNavBarIsVisible(page,false);NavigationPage.SetHasNavigationBar(page,false);
            if(page.GetValue(BodyProperty) is null&&page.Content is {} body)
            {
                page.SetValue(BodyProperty,body);Shell.SetTitleView(page,null);page.Content=null;
                var surface=new Grid {RowDefinitions=[new(GridLength.Auto),new(GridLength.Star)]};
                surface.Add(header);surface.Add(body,0,1);page.Content=surface;
            }
        }
        else
        {
            Shell.SetNavBarIsVisible(page,true);
            Shell.SetTitleView(page,header);
        }
        return true;
    }
    private static async Task ActivateAsync(ShopAdminHeaderView header)
    {
        try{await header.ActivateAsync();}
        catch(Exception error){System.Diagnostics.Debug.WriteLine($"Shop context header unavailable: {error.GetType().Name}");}
    }
    private static async Task RefreshAsync(CatalogViewModel customer)
    {
        try{await customer.RefreshHeaderAsync(forceSessionRefresh:false,showConnection:false);}
        catch(Exception error){System.Diagnostics.Debug.WriteLine($"Context header unavailable: {error.GetType().Name}");}
    }
}
