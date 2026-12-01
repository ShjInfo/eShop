using System.Collections.ObjectModel;
using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Pos;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.ViewModels;

public partial class PosMemberCheckoutViewModel(IPosMemberCheckoutService api,CustomerContext customers,IShopContext shops,IPosCheckoutPreferences preferences=null):ObservableObject
{
    private CancellationTokenSource _lifetime;
    private CustomerContext.Scope _scope;
    private int? _initialShop;
    private long _version;
    private bool _active;
    private bool _valid;
    private int? _knownShop;
    private long _planLoad;
    [ObservableProperty] private ShopMemberConsumptionPlan _consumptionPlan;
    [ObservableProperty] private string _consumptionPlanStatus="先进入店铺或收到本店清单。";
    public bool HasKnownShop=>_active&&_valid&&SelectedShop is not null&&SelectedShop.Id==_knownShop;
    public bool CanViewConsumptionTerms=>HasKnownShop&&ConsumptionPlan is {Enabled:true}&&!string.IsNullOrWhiteSpace(ConsumptionPlan.ConsumptionTerms);
    partial void OnConsumptionPlanChanged(ShopMemberConsumptionPlan value)=>OnPropertyChanged(nameof(CanViewConsumptionTerms));
    public ObservableCollection<ShopDirectoryEntry> Shops {get;}=[];
    public sealed record ShopChoice(ShopDirectoryEntry Shop,string Caption);
    public ObservableCollection<ShopChoice> ShopChoices {get;}=[];
    [ObservableProperty] private string _shopSearch="";
    [ObservableProperty] private string _shopSelectionHint="";
    [ObservableProperty] private string _shopChoicesHint="";
    [ObservableProperty] private bool _isChoosingShop;
    public string SelectedShopCaption=>SelectedShop is null?"平台会员 · 无需选店即可出示":ChoiceCaption(SelectedShop);
    public string ShopSelectionAction=>SelectedShop is null?"选店（可选）":"更换店铺";
    partial void OnShopSearchChanged(string value)=>RefreshShopChoices();
    public ObservableCollection<PosCustomerCheckout> Checkouts {get;}=[];
    [ObservableProperty] private ShopDirectoryEntry _selectedShop;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _canChooseShop;
    [ObservableProperty] private string _message="";
    [ObservableProperty] private string _memberCode="";
    [ObservableProperty] private string _memberSummary="";
    public bool HasMember=>!string.IsNullOrEmpty(MemberCode);
    public bool CanShowCode=>_valid&&!IsWorking;
    public bool CanRefresh=>CanShowCode;
    partial void OnIsWorkingChanged(bool value){OnPropertyChanged(nameof(CanShowCode));OnPropertyChanged(nameof(CanRefresh));}
    partial void OnMemberCodeChanged(string value){OnPropertyChanged(nameof(HasMember));OnPropertyChanged(nameof(CanRefresh));}
    partial void OnSelectedShopChanged(ShopDirectoryEntry value)
    {++_version;_knownShop=null;ConsumptionPlan=null;++_planLoad;OnPropertyChanged(nameof(HasKnownShop));OnPropertyChanged(nameof(CanViewConsumptionTerms));if(!PosMemberCode.IsPlatform(MemberCode))MemberCode=MemberSummary="";Checkouts.Clear();OnPropertyChanged(nameof(CanShowCode));OnPropertyChanged(nameof(SelectedShopCaption));OnPropertyChanged(nameof(ShopSelectionAction));}

    public async Task ActivateAsync()
    {
        Stop();_active=true;_lifetime=new();_scope=customers.Current.Scope;_initialShop=shops.CurrentShopId;
        _valid=_scope.IsAuthenticated;CanChooseShop=_initialShop is null;Shops.Clear();ShopChoices.Clear();SelectedShop=null;ShopSearch="";IsChoosingShop=false;
        ReviewReceiptBeforePayment=preferences?.ReviewReceipt(_scope)??true;
        customers.Changed+=ContextChanged;shops.ShopChanged+=ShopChanged;
        if(!_valid){Message="请先登录后使用会员付款码。";return;}
        await RunAsync(async ct=>
        {
            var entries=await api.ShopsAsync(ct);
            if(!_valid||!customers.IsCurrent(_scope))return;
            foreach(var entry in entries.DistinctBy(x=>x.Id))Shops.Add(entry);
            var recent=customers.RecentShops.Select(x=>Shops.FirstOrDefault(s=>s.Id==x.Id)).FirstOrDefault(x=>x is not null);
            var nearest=Shops.Where(x=>DistanceMeters(x)<=3000).OrderBy(DistanceMeters).FirstOrDefault();
            SelectedShop=_initialShop is { } id?Shops.FirstOrDefault(x=>x.Id==id):recent??nearest??(Shops.Count==1?Shops[0]:null);
            if(_initialShop==SelectedShop?.Id&&_initialShop is not null)ConfirmPaymentShop();
            ShopSelectionHint=_initialShop is not null?"当前店铺":recent is not null?"已预选本次登录最近进入的店铺，请核对店名。":nearest is not null?"已按已有定位预选附近店铺，请核对店名。":"出示平台会员码后由 POS 确定店铺，也可扫店铺码。";
            IsChoosingShop=false;RefreshShopChoices();
            Message="";
            if(SelectedShop is { } selected)await ReadCheckoutsAsync(selected.Id,_version,ct);
        });
        if(_active&&_valid)_=PollAsync(_lifetime.Token);
    }

    public void ChooseShop(ShopDirectoryEntry shop)
    {
        if(!_valid||!CanChooseShop||!Shops.Any(x=>x.Id==shop.Id)||!customers.IsCurrent(_scope))return;
        SelectedShop=shop;IsChoosingShop=false;ShopSelectionHint="已选择结账店铺，请核对店名后出示会员码。";
    }
    public Task ScanShopAsync(string value)=>RunAsync(async ct=>
    {
        if(!ShopPaymentEntryCode.TryRead(value,out var shopId))
            throw new FormatException("这不是街商汇店铺付款入口码。微信／支付宝收款码请用对应 App 扫描。");
        var shop=Shops.FirstOrDefault(x=>x.Id==shopId);
        if(shop is null)throw new FormatException("该店铺当前不可访问，请向店员核对入口码。");
        SelectedShop=shop;IsChoosingShop=false;
        ConfirmPaymentShop();
        ShopSelectionHint="已通过平台店铺码识别，请核对店名和清单金额。";
        Message="已识别本店，等待收银台发送当前账号的付款清单。";
        await ReadCheckoutsAsync(shopId,_version,ct);
    });
    private void RefreshShopChoices()
    {
        var query=ShopSearch?.Trim()??"";
        var recent=customers.RecentShops.Select((shop,index)=>(shop.Id,index)).ToDictionary(x=>x.Id,x=>x.index);
        var matches=Shops.Where(x=>query.Length==0||x.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||(x.Address?.Contains(query,StringComparison.OrdinalIgnoreCase)??false))
            .Where(x=>query.Length>0||customers.Location is null||recent.ContainsKey(x.Id)||DistanceMeters(x)<=3000)
            .OrderBy(x=>recent.GetValueOrDefault(x.Id,int.MaxValue)).ThenBy(DistanceMeters).ThenBy(x=>x.Name).Take(6).ToArray();
        ShopChoicesHint=query.Length>0?matches.Length==0?"未找到店铺，请换个关键词。":"搜索结果最多显示六家，可补充店名或地址缩小范围。"
            :customers.Location is null?"暂无可用定位，优先显示最近进入的店铺；可搜索店名或地址。"
            :"优先显示最近进入及附近 3 公里内的店铺；其他店铺可搜索。";
        ShopChoices.Clear();foreach(var shop in matches)ShopChoices.Add(new(shop,ChoiceCaption(shop)));
    }
    private string ChoiceCaption(ShopDirectoryEntry shop)
    {
        var recent=customers.RecentShops.Any(x=>x.Id==shop.Id)?" · 最近进入":"";
        var distance=DistanceMeters(shop);
        var nearby=double.IsFinite(distance)?distance<1000?$" · 约 {distance:0} 米":$" · 约 {distance/1000:0.0} 公里":"";
        return shop.Name+recent+nearby;
    }
    private double DistanceMeters(ShopDirectoryEntry shop)
    {
        var position=customers.Location;
        if(position is null||shop.Latitude is not { } latitude||shop.Longitude is not { } longitude
            ||!double.IsFinite(latitude)||!double.IsFinite(longitude)||Math.Abs(latitude)>90||Math.Abs(longitude)>180
            ||!double.IsFinite(position.Latitude)||!double.IsFinite(position.Longitude)||Math.Abs(position.Latitude)>90||Math.Abs(position.Longitude)>180)return double.PositiveInfinity;
        const double radians=Math.PI/180;
        var a=Math.Pow(Math.Sin((latitude-position.Latitude)*radians/2),2)+Math.Cos(position.Latitude*radians)*Math.Cos(latitude*radians)*Math.Pow(Math.Sin((longitude-position.Longitude)*radians/2),2);
        return 6371000*2*Math.Asin(Math.Sqrt(Math.Clamp(a,0,1)));
    }

    [RelayCommand] private Task JoinShopAsync()=>RunAsync(async ct=>
    {
        var shop=SelectedShop;var version=_version;if(shop is null)return;
        var member=await api.MemberAsync(shop.Id,ct);
        if(!Current(shop.Id,version))return;
        MemberCode=member.MemberCode;MemberSummary=member.Balance<0
            ?$"本店会员 {PosMemberCode.Mask(member.MemberCode)} · 积分欠额 {-member.Balance}，新赚积分优先抵扣"
            :$"本店会员 {PosMemberCode.Mask(member.MemberCode)} · 可用积分 {member.Balance}";
        Message="请向本店收银员出示会员码，待付款清单会显示在下方。";
        await ReadCheckoutsAsync(shop.Id,version,ct);
    });

    [RelayCommand] private Task ShowCodeAsync()=>RunAsync(async ct=>
    {
        var result=await api.PlatformMemberAsync(true,ct);
        if(!_active||!_valid||!customers.IsCurrent(_scope))return;
        MemberCode=result.Code;MemberSummary="有效至 "+result.ExpiresOnUtc.ToLocalTime().ToString("HH:mm");
        Message="";
        await ApplyInboxAsync(result,ct);
    });

    private async Task<bool> ApplyInboxAsync(PlatformMemberState inbox,CancellationToken ct)
    {
        if(!_active||!_valid||!customers.IsCurrent(_scope))return false;
        foreach(var notice in inbox.Checkouts.Where(x=>x.ExpiresOnUtc>DateTimeOffset.UtcNow))
        {
            var shop=Shops.FirstOrDefault(x=>x.Id==notice.ShopId);if(shop is null)continue;
            var version=_version;var rows=await api.CheckoutsAsync(shop.Id,ct);
            if(!_active||!_valid||!customers.IsCurrent(_scope)||version!=_version)return false;
            if(!rows.Any(x=>x.ShopId==shop.Id&&x.CheckoutKey==notice.CheckoutKey&&x.State is "PendingCustomer" or "CustomerConfirmed" or "CustomerReportedPaid"))continue;
            if(SelectedShop?.Id!=shop.Id)SelectedShop=shop;
            if(!HasKnownShop)ConfirmPaymentShop();
            IsChoosingShop=false;ShopSelectionHint="收银台已发送本店清单，无需手动选店；请核对店名和金额。";
            Checkouts.Clear();foreach(var row in rows.Where(x=>x.ShopId==shop.Id))Checkouts.Add(row);
            await ApplyCheckoutPreferenceAsync(shop.Id,_version,ct);
            return true;
        }
        return false;
    }

    private void ConfirmPaymentShop()
    {
        _knownShop=SelectedShop?.Id;OnPropertyChanged(nameof(HasKnownShop));OnPropertyChanged(nameof(CanViewConsumptionTerms));
        _=ReadConsumptionPlanAsync();
    }
    public async Task ReadConsumptionPlanAsync()
    {
        if(!HasKnownShop)return;var shop=SelectedShop.Id;var version=_version;var load=++_planLoad;
        ConsumptionPlan=null;ConsumptionPlanStatus="正在读取本店消费条款…";
        try
        {
            var plan=await api.ConsumptionPlanAsync(shop,_lifetime.Token);
            if(!Current(shop,version)||!HasKnownShop||load!=_planLoad)return;
            if(plan.ShopId!=shop)throw new InvalidOperationException("本店计划归属不匹配。");
            ConsumptionPlan=plan;ConsumptionPlanStatus=CanViewConsumptionTerms?"查看本店会员营销计划的消费条款。":"本店暂无启用且包含消费条款的会员营销计划。";
        }
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception){if(Current(shop,version)&&load==_planLoad)ConsumptionPlanStatus="本店计划暂不可用，请稍后刷新。";}
    }
    public async Task<CustomerConsumptionPage> ReadConsumptionHistoryAsync(int page)
    {
        if(!HasKnownShop)return null;var shop=SelectedShop.Id;var version=_version;
        var history=await api.ConsumptionHistoryAsync(shop,page,_lifetime.Token);
        return Current(shop,version)&&HasKnownShop&&history.ShopId==shop?history:null;
    }

    [RelayCommand] private Task RefreshAsync()=>RunAsync(async ct=>
    {
        var inbox=await api.PlatformMemberAsync(false,ct);
        var applied=await ApplyInboxAsync(inbox,ct);
        if(!_valid||!customers.IsCurrent(_scope))return;
        if(PosMemberCode.IsPlatform(MemberCode)&&inbox.ExpiresOnUtc<=DateTimeOffset.UtcNow){MemberCode=MemberSummary="";Message="付款码已过期，请点击码区右上角更新。";}
        if(!applied&&SelectedShop is { } shop)await ReadCheckoutsAsync(shop.Id,_version,ct);
    });

    public Task DecideAsync(PosCustomerCheckout checkout,bool confirm)=>RunAsync(async ct=>
    {
        var shop=SelectedShop;var version=_version;
        if(shop is null||checkout.ShopId!=shop.Id||!Checkouts.Any(x=>x.CheckoutKey==checkout.CheckoutKey))return;
        await api.DecideAsync(shop.Id,checkout.CheckoutKey,confirm,ct);
        if(!Current(shop.Id,version))return;
        Message=confirm?"清单已确认，尚未付款。本店在线支付开通后才能在 App 付款。":"已拒绝此清单，请与收银员核对。";
        await ReadCheckoutsAsync(shop.Id,version,ct);
    });

    public Task ReportAsync(PosCustomerCheckout checkout,string method,string reference)=>RunAsync(async ct=>
    {
        var shop=SelectedShop;var version=_version;
        if(shop is null||checkout.ShopId!=shop.Id||!Checkouts.Any(x=>x.CheckoutKey==checkout.CheckoutKey))return;
        await api.ReportAsync(shop.Id,checkout.CheckoutKey,new(method,checkout.Amount,reference),ct);
        if(!Current(shop.Id,version))return;
        Message="已通知本店核实到账，这不是支付成功凭证。";await ReadCheckoutsAsync(shop.Id,version,ct);
    });

    private async Task ReadCheckoutsAsync(int shop,long version,CancellationToken ct)
    {
        var rows=await api.CheckoutsAsync(shop,ct);
        if(!Current(shop,version))return;
        Checkouts.Clear();foreach(var row in rows.Where(x=>x.ShopId==shop))Checkouts.Add(row);
        await ApplyCheckoutPreferenceAsync(shop,version,ct);
    }
    private bool Current(int shop,long version)=>_active&&_valid&&version==_version&&SelectedShop?.Id==shop&&customers.IsCurrent(_scope);
    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if(!_active||!_valid||IsWorking)return;IsWorking=true;var lifetime=_lifetime;
        try{await action(lifetime.Token);}
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception error)
        {if(_active&&_valid&&_lifetime==lifetime)Message=error is HttpRequestException or TaskCanceledException?"结账服务暂不可用，请刷新重试。":error.Message;}
        finally{if(_lifetime==lifetime)IsWorking=false;}
    }
    private async Task PollAsync(CancellationToken ct)
    {
        try
        {
            while(!ct.IsCancellationRequested)
            {await Task.Delay(TimeSpan.FromSeconds(4),ct);if(_active&&_valid&&!IsWorking)await RefreshAsync();}
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
    }
    private void ShopChanged(object sender,EventArgs args)=>ContextChanged();
    private void ContextChanged()
    {
        if(!_active||customers.IsCurrent(_scope)&&shops.CurrentShopId==_initialShop)return;
        void Clear(){_valid=false;_lifetime?.Cancel();++_version;ClearPersonal();Shops.Clear();ShopChoices.Clear();SelectedShop=null;IsChoosingShop=false;Message="账号或店铺已切换，请返回后重新打开会员码。";OnPropertyChanged(nameof(CanShowCode));}
        if(Application.Current?.Dispatcher is {IsDispatchRequired:true} dispatcher)dispatcher.Dispatch(Clear);else Clear();
    }
    private void ClearPersonal(){MemberCode=MemberSummary="";Checkouts.Clear();_directCheckoutAttempts.Clear();}
    public void Stop()
    {
        _active=false;_valid=false;_lifetime?.Cancel();++_version;IsWorking=false;ClearPersonal();
        _knownShop=null;ConsumptionPlan=null;++_planLoad;OnPropertyChanged(nameof(HasKnownShop));OnPropertyChanged(nameof(CanViewConsumptionTerms));
        customers.Changed-=ContextChanged;shops.ShopChanged-=ShopChanged;
    }
}
