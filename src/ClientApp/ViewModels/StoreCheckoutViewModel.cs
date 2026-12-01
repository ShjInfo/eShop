using System.Collections.ObjectModel;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.OpenUrl;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;
using eShop.StoreCommerce;

namespace eShop.ClientApp.ViewModels;
public partial class StoreCheckoutViewModel(IStoreCommerceService service,IDialogService dialogs,INavigationService navigation,
    IIdentityService identity=null,IOpenUrlService openUrl=null,CustomerContext customers=null):ViewModelBase(navigation)
{
    private CustomerContext.Scope _cartCustomerScope;
    private int? _requestedShop;
    [ObservableProperty] private bool _isOrdersMode;
    public string PageTitle => IsOrdersMode ? "店铺订单" : "购物车结算";
    partial void OnIsOrdersModeChanged(bool value) => OnPropertyChanged(nameof(PageTitle));
    [ObservableProperty] private bool _isShopLocked;
    public bool CanChooseShop => false;
    partial void OnIsShopLockedChanged(bool value) => OnPropertyChanged(nameof(CanChooseShop));
    private CancellationTokenSource _lifetime=new();
    private StoreCheckoutRequest _pending;
    private (int ShopId, Guid OrderId)? _receiptOrder;
    private string _subject;
    private string _verifiedPickupCode;
    private int? _verifiedPickupShop;
    [ObservableProperty] private string _pickupEntryInput="";
    [ObservableProperty] private string _pickupBarcodeInput="";
    [ObservableProperty] private bool _pickup;
    public bool CanScanCamera=>OperatingSystem.IsAndroid()||OperatingSystem.IsIOS();
    public bool RequiresShipping=>!Pickup;
    private (int ShopId,string Code,Guid Key)? _pendingClaim;
    [ObservableProperty] private string _campaignCode="";
    [ObservableProperty] private string _taskGrantCode="";
    [ObservableProperty] private string _taskInviteCode="";
    public ObservableCollection<ShopDirectoryEntry> Shops {get;}=[];
    public ObservableCollection<StoreOrder> Orders {get;}=[];
    public ObservableCollection<StoreBundleOption> Bundles {get;}=[];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusinessHoursNotice))]
    [NotifyPropertyChangedFor(nameof(HasBusinessHoursNotice))]
    private ShopDirectoryEntry _currentShop;
    public string BusinessHoursNotice => CurrentShop is { IsOpen: false } shop
        ? shop.BusinessHoursMessage ?? "本店休息中，仍可下单，营业后处理。" : "";
    public bool HasBusinessHoursNotice => BusinessHoursNotice.Length > 0;
    [ObservableProperty] private StoreCart _cart;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _message="";
    [ObservableProperty] private string _receipt="";
    [ObservableProperty] private string _recipient="";
    [ObservableProperty] private string _phone="";
    [ObservableProperty] private string _address="";
    [ObservableProperty] private string _couponInput="";
    [ObservableProperty] private string _pointInput="";
    public bool HasShop=>CurrentShop is not null;
    public bool HasCart=>Cart is not null;
    public bool CanSubmit=>!IsWorking&&Cart?.CanCheckout==true&&(Pickup?!string.IsNullOrWhiteSpace(_verifiedPickupCode):
        !string.IsNullOrWhiteSpace(Recipient)&&!string.IsNullOrWhiteSpace(Phone)&&!string.IsNullOrWhiteSpace(Address));
    partial void OnPickupChanged(bool value){_pending=null;OnPropertyChanged(nameof(RequiresShipping));OnPropertyChanged(nameof(CanSubmit));}
    public string TotalText=>Cart is null?"":$"应付金额：{eShop.ClientApp.Services.Theme.CurrencyDisplayState.Current.Format(
        Cart.Total-(Cart.CurrencyCode=="CNY" && long.TryParse(PointInput,out var points) && points>0 && points/100m<Cart.Total ? points/100m : 0),Cart.CurrencyCode)}";
    partial void OnPointInputChanged(string value)=>OnPropertyChanged(nameof(TotalText));
    public string CheckoutPaymentHint=>Cart?.HasPaymentCashier==true
        ?"提交后生成待付款订单并打开收银台。付款前将预留库存，可在下方取消订单。"
        :"本次仅生成待付款订单，不会扣款。订单将预留库存，可在下方取消；正式支付稍后开放。";
    partial void OnCartChanged(StoreCart value)
    {
        OnPropertyChanged(nameof(HasCart));OnPropertyChanged(nameof(CanSubmit));OnPropertyChanged(nameof(TotalText));OnPropertyChanged(nameof(CheckoutPaymentHint));
        if(value is null||customers is null||_cartCustomerScope is null)return;
        if(!customers.IsCurrent(_cartCustomerScope))
        {Cart=null;Message="账号已切换，请重新加载本店购物车。";return;}
        if(CurrentShop is not null)customers.TrySetBasketCount(_cartCustomerScope,CurrentShop.Id,value.Items.Sum(item=>item.Quantity));
    }
    partial void OnCurrentShopChanged(ShopDirectoryEntry value)=>OnPropertyChanged(nameof(HasShop));
    partial void OnIsWorkingChanged(bool value)=>OnPropertyChanged(nameof(CanSubmit));
    partial void OnRecipientChanged(string value)=>OnPropertyChanged(nameof(CanSubmit));
    partial void OnPhoneChanged(string value)=>OnPropertyChanged(nameof(CanSubmit));
    partial void OnAddressChanged(string value)=>OnPropertyChanged(nameof(CanSubmit));
    public override void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        IsOrdersMode=query.TryGetValue("section",out var section)&&section?.ToString()=="orders";
        _requestedShop=ShopContext.ReadShopId(query);
        IsShopLocked=query.TryGetValue("lockShop",out var locked)&&bool.TryParse(locked?.ToString(),out var value)&&value;
        if(IsShopLocked&&!_requestedShop.HasValue)throw new ArgumentException("本店购物车必须指定所属店铺。");
        _requestedShop ??= customers?.CurrentShop?.Id;
        if(_requestedShop.HasValue)IsShopLocked=true;
    }
    public override Task InitializeAsync()
    {
        if(_lifetime.IsCancellationRequested){_lifetime.Dispose();_lifetime=new();}
        return RunAsync(async ct=>
        {
            Cart=null;CurrentShop=null;Orders.Clear();Shops.Clear();Bundles.Clear();CouponInput="";
            foreach(var shop in await service.GetCheckoutStoresAsync(ct))
                if(!IsShopLocked||shop.Id==_requestedShop)Shops.Add(shop);
            var selected=_requestedShop.HasValue?Shops.FirstOrDefault(x=>x.Id==_requestedShop):Shops.Count==1?Shops[0]:null;
            if(selected is not null){if(_verifiedPickupShop!=selected.Id)ClearPickup();CurrentShop=selected;await LoadAsync(ct);}
            else { ClearReceipt();ClearPickup(); Message=IsShopLocked?"商品所属店铺暂不可访问，请返回商品列表重试。":"请从街图、商品或订单入口进入本店。"; }
        });
    }
    public void Stop()=>_lifetime.Cancel();
    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if(IsWorking)return;IsWorking=true;Message="";
        _cartCustomerScope=customers?.Current.Scope;
        try
        {
            if(identity is not null)
            {
                var user=await identity.GetUserInfoAsync();
                if(string.IsNullOrWhiteSpace(user?.UserId)||user.IsGuest)throw new InvalidOperationException("请先使用注册客户账号登录。");
                if(_subject is not null&&_subject!=user.UserId)
                {
                    _subject=user.UserId;_pending=null;_pendingClaim=null;Cart=null;CurrentShop=null;Orders.Clear();Shops.Clear();Bundles.Clear();ClearReceipt();ClearPickup();Recipient=Phone=Address=CouponInput=PointInput=TaskGrantCode=TaskInviteCode="";
                    throw new InvalidOperationException("账号已切换，已清除上一账号的结算信息，请重新加载店铺列表。");
                }
                _subject=user.UserId;
            }
            await action(_lifetime.Token);
        }
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){Message=ex.Message;}
        finally{IsWorking=false;}
    }
    private async Task LoadAsync(CancellationToken ct)
    {
        if(CurrentShop is null)return;
        Cart=null;Bundles.Clear();CouponInput=PointInput=CampaignCode=TaskGrantCode=TaskInviteCode="";
        if (!IsOrdersMode) try
        {
            Cart=await service.GetStoreCartAsync(CurrentShop.Id,ct);
            CouponInput=Cart.CouponCode??"";
            foreach(var bundle in await service.GetStoreBundleOptionsAsync(CurrentShop.Id,ct))Bundles.Add(bundle);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex){Message="本店购物车暂不可用："+ex.Message;}
        var orders=await service.GetStoreOrdersAsync(CurrentShop.Id,ct);ct.ThrowIfCancellationRequested();Orders.Clear();foreach(var order in orders)Orders.Add(order);
        if(_receiptOrder is { } tracked && tracked.ShopId==CurrentShop.Id)
            UpdateReceipt(orders.FirstOrDefault(order=>order.RequestId==tracked.OrderId));
        else
            ClearReceipt();
    }
    private void ClearReceipt(){_receiptOrder=null;Receipt="";}
    private void UpdateReceipt(StoreOrder order)=>Receipt=order is null?""
        :$"订单 {order.OrderNumber}：{order.StatusText}，金额 {eShop.ClientApp.Services.Theme.CurrencyDisplayState.Current.Format(order.Total,order.CurrencyCode)}。";
    [RelayCommand] private Task OpenStoreAsync(ShopDirectoryEntry shop)=>RunAsync(async ct=>
    {
        if(shop is null||IsShopLocked&&shop.Id!=_requestedShop)return;
        if(CurrentShop?.Id!=shop.Id){ClearReceipt();ClearPickup();}
        CurrentShop=shop;_pending=null;await LoadAsync(ct);
    });
    [RelayCommand] private Task RefreshAsync()=>RunAsync(LoadAsync);
    [RelayCommand] private Task EnterPickupAsync()=>RunAsync(async ct=>
    {
        var code=PickupEntryInput.Trim();
        var parts=code.Split(':');
        if(parts is not ["STORE",var shopText,_]||!int.TryParse(shopText,out var id)||
            Shops.FirstOrDefault(shop=>shop.Id==id) is not { } shop)
        {Message="请扫描有效的本店入口码。";return;}
        await service.ValidatePickupEntryAsync(id,new(code),ct);
        if(CurrentShop?.Id!=id)ClearReceipt();
        CurrentShop=shop;
        _pending=null;_verifiedPickupCode=code;_verifiedPickupShop=id;Pickup=true;
        await LoadAsync(ct);
        Message="已进入本店扫码购。";
    });
    [RelayCommand] private Task ScanPickupProductAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null||Cart is null||_verifiedPickupCode is null)
        {Message="请先验证店铺入口码。";return;}
        var found=await service.FindPickupProductAsync(CurrentShop.Id,new(_verifiedPickupCode,PickupBarcodeInput),ct);
        var line=Cart.Items.FirstOrDefault(item=>item.ProductId==found.ProductId&&item.BundleId is null&&item.AttributeValueIds.Length==0);
        Cart=await service.ChangeStoreCartAsync(CurrentShop.Id,new(found.ProductId,(line?.Quantity??0)+1,Cart.Revision),ct);
        _pending=null;PickupBarcodeInput="";
        Message="已加入本店购物车。";
    });
    private void ClearPickup(){_verifiedPickupCode=null;_verifiedPickupShop=null;PickupEntryInput=PickupBarcodeInput="";Pickup=false;}
    [RelayCommand] private Task CancelPaidPickupAsync(StoreOrder order)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||order?.CanCancelPickup!=true)return;
        if(!await dialogs.ShowConfirmationAsync("取消自提并原路退款？","取消自提","确认","返回"))return;
        await service.CancelPaidPickupAsync(CurrentShop.Id,order.RequestId,ct);
        await LoadAsync(ct);
    });
    private Task ChangeAsync(StoreCartLine line,int quantity)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||Cart is null||line is null)return;
        Cart=await service.ChangeStoreCartAsync(CurrentShop.Id,new(line.ProductId,quantity,Cart.Revision)
        {BundleId=line.BundleId,AttributeValueIds=line.AttributeValueIds},ct);_pending=null;
    });
    [RelayCommand] private Task AddBundleAsync(StoreBundleOption bundle)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||Cart is null||bundle?.CanPurchase!=true)return;
        var quantity=(Cart.Items.FirstOrDefault(line=>line.BundleId==bundle.Id)?.Quantity??0)+1;
        Cart=await service.ChangeStoreCartAsync(CurrentShop.Id,new(0,quantity,Cart.Revision){BundleId=bundle.Id},ct);
        _pending=null;Message=$"「{bundle.Name}」已加入本店购物车。";
    });
    [RelayCommand] private Task CreateTaskInviteAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null)return;
        var code=await service.CreateTaskInviteAsync(CurrentShop.Id,ct);
        await dialogs.ShowAlertAsync($"邀请码 {code:D}。受邀人请在本店首单付款前绑定。","本店邀请","确定");
    });
    [RelayCommand] private Task BindTaskInviteAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null)return;
        if(!Guid.TryParse(TaskInviteCode,out var code)){Message="请输入有效邀请码。";return;}
        await service.BindTaskInviteAsync(CurrentShop.Id,code,ct);
        TaskInviteCode="";
        Message="邀请码已绑定，完成本店首单付款后计入邀请任务。";
    });
    [RelayCommand] private Task ViewTasksAsync()=>ReadTasksAsync(false);
    [RelayCommand] private Task CheckInAsync()=>ReadTasksAsync(true);
    private Task ReadTasksAsync(bool signIn)=>RunAsync(async ct=>
    {
        if(CurrentShop is null)return;
        var tasks=await service.GetTasksAsync(CurrentShop.Id,signIn,ct);
        var summary=tasks.Length==0?"本店暂无任务。":string.Join("\n",tasks.Select(item=>
            $"{item.Name} · {item.Progress:0.####}/{item.Threshold:0.####} · {item.Reward} · {(item.CompletedOnUtc.HasValue?"已发券":item.SoldOut?"券已发完":"进行中")}"));
        await dialogs.ShowAlertAsync(summary,"本店任务","确定");
    });

    [RelayCommand] private Task ViewTaskWalletAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null)return;
        var coupons=await service.GetTaskWalletAsync(CurrentShop.Id,ct);
        var summary=coupons.Length==0?"暂无任务券。":string.Join("\n",coupons.Select(coupon=>
            $"{coupon.TaskName} · {coupon.CouponName} · {coupon.Status switch { "unused"=>"可用","used"=>"已用","expired"=>"过期",_=>"不可用" }}\n{coupon.Code}"));
        await dialogs.ShowAlertAsync(summary,"本店任务券包","确定");
    });

    [RelayCommand] private Task ViewClaimedCouponsAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null)return;
        var grants=await service.GetClaimedCouponsAsync(CurrentShop.Id,ct);
        var detail=grants.Length==0 ? "暂无可用 POS 券。" :
            string.Join("\n",grants.Select(grant=>$"{grant.Code} · {grant.ExpiresOnUtc.ToLocalTime():yyyy-MM-dd HH:mm} 到期"));
        await dialogs.ShowAlertAsync(detail,"本店可用 POS 券","确定");
    });
    [RelayCommand] private Task ClaimCouponAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null || string.IsNullOrWhiteSpace(CampaignCode))return;
        var code=CampaignCode.Trim().ToUpperInvariant();
        if(_pendingClaim is not { } prior || prior.ShopId!=CurrentShop.Id || prior.Code!=code)
            _pendingClaim=(CurrentShop.Id,code,Guid.NewGuid());
        var grant=await service.ClaimStoreCouponAsync(CurrentShop.Id,new(code,_pendingClaim.Value.Key),ct);
        await dialogs.ShowAlertAsync($"到本店 POS 出示会员码和券码 {grant.Code}。","领券成功", "确定");
        Message=$"本店 POS 券码 {grant.Code}";
        _pendingClaim=null;
    });
    [RelayCommand] private Task ApplyCouponAsync()=>ChangeCouponAsync(CouponInput);
    [RelayCommand] private Task RemoveCouponAsync()=>ChangeCouponAsync(null);
    private Task ChangeCouponAsync(string code)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||Cart is null)return;
        Cart=await service.ChangeStoreCouponAsync(CurrentShop.Id,new(code,Cart.Revision),ct);
        CouponInput=Cart.CouponCode??"";_pending=null;
    });
    [RelayCommand] private Task IncreaseAsync(StoreCartLine line)=>line is null?Task.CompletedTask:ChangeAsync(line,line.Quantity+1);
    [RelayCommand] private Task DecreaseAsync(StoreCartLine line)=>line is null?Task.CompletedTask:ChangeAsync(line,Math.Max(0,line.Quantity-1));
    [RelayCommand] private Task RemoveAsync(StoreCartLine line)=>ChangeAsync(line,0);
    [RelayCommand] private Task SubmitAsync()=>RunAsync(async ct=>
    {
        if(CurrentShop is null||Cart?.CanCheckout!=true)return;
        if(Pickup&&_verifiedPickupCode is null){Message="请先验证店铺入口码。";return;}
        if(!Pickup&&(string.IsNullOrWhiteSpace(Recipient)||string.IsNullOrWhiteSpace(Phone)||string.IsNullOrWhiteSpace(Address))){Message="请填写收件人、联系电话和收货地址。";return;}
        var grantCode=string.IsNullOrWhiteSpace(TaskGrantCode)?null:TaskGrantCode.Trim();
        var grantDiscount=_pending is null && grantCode is not null
            ? await service.QuoteTaskCouponAsync(CurrentShop.Id,new(grantCode,Cart.Revision),ct) : 0;
        var chargeable=Cart.Total-grantDiscount;
        var points=0L;
        if(_pending is null && !string.IsNullOrWhiteSpace(PointInput) &&
            (!long.TryParse(PointInput,out points) || points<0 || (points>0 && (Cart.CurrencyCode!="CNY" || points/100m>=chargeable))))
        {Message="请输入有效的积分数。每 100 分抵 1 元，需保留正数待付款金额。";return;}
        var request=_pending??new StoreCheckoutRequest(Guid.NewGuid(),Cart.Revision,chargeable-points/100m,
            new(Recipient.Trim(),Phone.Trim(),Address.Trim())){ExpectedQuote=Cart.Quote,RedeemPoints=points,GrantCode=grantCode,
                Pickup=Pickup,PickupEntryCode=Pickup?_verifiedPickupCode:null};
        var fulfilment=request.Pickup?"到店自提，付款后向店员出示提货码。"
            :$"收件人：{request.Shipping.Recipient}\n地址：{request.Shipping.Address}";
        if(!await dialogs.ShowConfirmationAsync($"店铺：{CurrentShop.Name}\n金额：{eShop.ClientApp.Services.Theme.CurrencyDisplayState.Current.Format(request.ExpectedTotal,Cart.CurrencyCode)}\n{fulfilment}\n\n提交后生成待付款订单并预留库存，配置收银台的店铺将打开付款页面。","确认下单","提交订单","返回修改"))return;
        ct.ThrowIfCancellationRequested();_pending=request;
        StoreOrder order;
        try
        {
            order=await service.SubmitStoreOrderAsync(CurrentShop.Id,request,ct);
        }
        catch(Exception ex)when(ex is HttpRequestException or TaskCanceledException)
        {Message="提交结果尚未确认，请刷新查看订单或再次点击提交；重试会使用同一提交标识，不会重复下单。";return;}
        catch(InvalidOperationException ex){_pending=null;Message=ex.Message;await LoadAsync(ct);return;}
        _pending=null;
        _receiptOrder=(CurrentShop.Id,order.RequestId);
        UpdateReceipt(order);
        await OpenPaymentAsync(order,ct);
        await LoadAsync(ct);
    });
    [RelayCommand] private Task ResumePaymentAsync(StoreOrder order)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||order?.CanResumePayment!=true)return;
        var updated=await service.ResumeStorePaymentAsync(CurrentShop.Id,order.RequestId,ct);
        await OpenPaymentAsync(updated,ct);
        await LoadAsync(ct);
    });
    private async Task OpenPaymentAsync(StoreOrder order,CancellationToken ct)
    {
        if(!order.CanResumePayment)return;
        ct.ThrowIfCancellationRequested();
        if(openUrl is null || !Uri.TryCreate(order.PayUrl,UriKind.Absolute,out var uri) ||
            (uri.Scheme!=Uri.UriSchemeHttps && (uri.Scheme!=Uri.UriSchemeHttp||!uri.IsLoopback)))
        {Message="收银台暂不可用，可在订单中继续付款。";return;}
        try {await openUrl.OpenUrl(uri.AbsoluteUri);}
        catch(Exception ex)when(ex is not OperationCanceledException)
        {Message="无法打开收银台，可在订单中继续付款。";}
    }
    [RelayCommand] private Task CancelAsync(StoreOrder order)=>RunAsync(async ct=>
    {
        if(CurrentShop is null||order is null||!order.CanCancel)return;
        if(!await dialogs.ShowConfirmationAsync($"取消订单 {order.OrderNumber} 并释放预留库存？","取消待付款订单","确认取消","保留订单"))return;
        ct.ThrowIfCancellationRequested();await service.CancelStoreOrderAsync(CurrentShop.Id,order.RequestId,ct);await LoadAsync(ct);Message="订单已取消，库存已释放。";
    });
}
