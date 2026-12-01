#nullable enable
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Basket;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.ViewModels.Base;
using eShop.StoreCommerce;

namespace eShop.ClientApp.ViewModels;

public partial class CustomerCartViewModel(CustomerCartReader reader,INavigationService navigation,CustomerContext customers):ViewModelBase(navigation)
{
    private CustomerCartSnapshot? _snapshot;
    private CancellationTokenSource _lifetime=new();
    private bool _watching;
    private int _request;
    private CustomerContext.Scope? _customer;
    private int? _shopFilter;
    private bool CurrentContext()=>_customer is not null&&customers.IsCurrent(_customer)&&customers.CurrentShop?.Id==_shopFilter;
    public IReadOnlyList<StoreCartGroup> Groups=>_snapshot?.Groups??[];
    public string Picture(StoreCartGroup group,StoreCartLine line)=>reader.ImageUrl(group,line);
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _message="";
    public override async Task InitializeAsync()
    {
        if(IsWorking)return;
        if(_lifetime.IsCancellationRequested){_lifetime.Dispose();_lifetime=new();}
        if(!_watching){customers.Changed+=AccountChanged;_watching=true;}
        var request=++_request;
        _customer=customers.Current.Scope;_shopFilter=customers.CurrentShop?.Id;
        IsWorking=true;
        try
        {
            _snapshot=null;OnPropertyChanged(nameof(Groups));
            var result=await reader.ReadAsync(_lifetime.Token,_shopFilter);
            if(request!=_request||!CurrentContext())return;
            _snapshot=result;
            Message=!_snapshot.Customer.IsAuthenticated?"请登录后查看购物车。":Groups.Count==0?(_shopFilter.HasValue?"本店购物车还是空的。":"购物车还是空的。"):_snapshot.HasErrors?"部分店铺暂不可读，请刷新核对。":_shopFilter.HasValue?"本店商品，仅在本店结算。":"各店分别下单、分别付款。";
            OnPropertyChanged(nameof(Groups));
        }
        catch(OperationCanceledException){ }
        catch(Exception error)when(error is HttpRequestException or InvalidOperationException)
        {if(request==_request)Message="购物车暂时无法读取，请刷新重试。";}
        finally{if(request==_request)IsWorking=false;}
    }
    private void AccountChanged()
    {
        if(_customer is null||CurrentContext())return;
        ++_request;_lifetime.Cancel();_snapshot=null;IsWorking=false;Message="账号或店铺已变化，正在重新读取。";OnPropertyChanged(nameof(Groups));
        _=InitializeAsync();
    }
    public async Task ChangeAsync(StoreCartGroup group,StoreCartLine line,int quantity)
    {
        if(IsWorking||_snapshot is null||!CurrentContext())return;
        var request=++_request;IsWorking=true;var success=false;
        try{await reader.ChangeAsync(_snapshot,group,line,quantity,_lifetime.Token);success=true;}
        catch(OperationCanceledException){ }
        catch(Exception error)when(error is HttpRequestException or InvalidOperationException)
        {if(request==_request)Message="未确认修改成功，请刷新核对后再操作。";}
        finally{if(request==_request)IsWorking=false;}
        if(success&&request==_request)await InitializeAsync();
    }
    public async Task CheckoutAsync(StoreCartGroup group,Func<Task>? beforeNavigate=null)
    {
        if(IsWorking||_snapshot is null||!CurrentContext()||!reader.IsCurrent(_snapshot)||!Groups.Contains(group)||!group.CanCheckout)return;
        var scope=_snapshot.Customer;
        if(beforeNavigate is not null)await beforeNavigate();
        if(!customers.IsCurrent(scope))return;
        await NavigationService.NavigateToAsync("StoreCheckout",new Dictionary<string,object>{["shopId"]=group.ShopId,["lockShop"]=true});
    }
    public void Stop(){++_request;_lifetime.Cancel();if(_watching){customers.Changed-=AccountChanged;_watching=false;}_customer=null;_snapshot=null;IsWorking=false;OnPropertyChanged(nameof(Groups));}
}
