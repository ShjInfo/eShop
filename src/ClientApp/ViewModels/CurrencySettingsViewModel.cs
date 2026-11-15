using System.Collections.ObjectModel;
using System.Globalization;
using eShop.CurrencyDisplay;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class CurrencyEditorRow:ObservableObject
{
    [ObservableProperty] private string _code="";
    [ObservableProperty] private string _name="";
    [ObservableProperty] private string _symbol="";
    [ObservableProperty] private string _rate="";
    [ObservableProperty] private string _decimalPlaces="2";
    [ObservableProperty] private bool _enabled=true;
    public string DisplayName=>$"{Code} · {Name}";
    partial void OnCodeChanged(string value)=>OnPropertyChanged(nameof(DisplayName));
    partial void OnNameChanged(string value)=>OnPropertyChanged(nameof(DisplayName));
}

public partial class CurrencySettingsViewModel(ICurrencySettingsService service,IShopWorkspaceService stores,INavigationService navigation):ViewModelBase(navigation)
{
    [ObservableProperty] private bool _isPlatform;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _message="";
    [ObservableProperty] private ShopDirectoryEntry _currentShop;
    [ObservableProperty] private DisplayCurrency _selectedCurrency;
    [ObservableProperty] private CurrencyEditorRow _selectedPlatformCurrency;
    [ObservableProperty] private string _shopCurrencyMode="";
    [ObservableProperty] private string _latestRatesInfo="";
    public bool IsShop=>!IsPlatform;
    public bool CanEdit=>!IsWorking;
    public bool CanSelectCurrency=>CanEdit&&CurrentShop is not null;
    public ObservableCollection<DisplayCurrency> CurrencyOptions {get;}=[];
    public ObservableCollection<CurrencyEditorRow> Currencies {get;}=[];
    private long _revision;
    private string _savedShopCode;
    private int? _requestedShopId;
    private CancellationTokenSource _lifetime=new();
    partial void OnIsPlatformChanged(bool value)=>OnPropertyChanged(nameof(IsShop));
    partial void OnIsWorkingChanged(bool value){OnPropertyChanged(nameof(CanEdit));OnPropertyChanged(nameof(CanSelectCurrency));}
    partial void OnCurrentShopChanged(ShopDirectoryEntry value)=>OnPropertyChanged(nameof(CanSelectCurrency));
    public override void ApplyQueryAttributes(IDictionary<string,object> query)
    {
        IsPlatform=query.TryGetValue("platform",out var value)&&Convert.ToBoolean(value);
        _requestedShopId=query.TryGetValue("shopId",out var shop)&&int.TryParse(Convert.ToString(shop),out var id)&&id>0?id:null;
    }
    public override Task InitializeAsync()
    {
        if(_lifetime.IsCancellationRequested){_lifetime.Dispose();_lifetime=new();}
        return RefreshAsync();
    }
    public void Stop()=>_lifetime.Cancel();
    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if(IsWorking)return;IsWorking=true;Message="";
        try{await action(_lifetime.Token);}
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception ex){Message=ex.Message;}
        finally{IsWorking=false;}
    }
    [RelayCommand] private Task RefreshAsync()=>RunAsync(async ct=>
    {
        if(IsPlatform){LoadPlatform(await service.GetCurrencyDisplayAsync(ct));LatestRatesInfo="";return;}
        var selected=_requestedShopId??CurrencyDisplayState.Current.LastShopId;
        var shops=(await stores.GetStoreDirectoryAsync(true,ct)).Where(x=>x.CanManage).ToList();
        CurrentShop=shops.FirstOrDefault(x=>x.Id==selected)??(!_requestedShopId.HasValue&&shops.Count==1?shops[0]:null);
        if(CurrentShop is null){CurrencyOptions.Clear();SelectedCurrency=null;ShopCurrencyMode="";Message=shops.Count==0?"暂无可管理的店铺。":"请先进入要管理的店铺，再打开货币设定。";return;}
        await LoadShopAsync(ct);
    });
    private void LoadPlatform(CurrencyDisplayConfiguration config)
    {
        _revision=config.Revision;Currencies.Clear();
        foreach(var row in config.Currencies)Currencies.Add(new(){Code=row.Code,Name=row.Name,Symbol=row.Symbol,Rate=row.Rate==0?"":row.Rate.ToString(CultureInfo.CurrentCulture),DecimalPlaces=row.DecimalPlaces.ToString(),Enabled=row.Enabled});
        SelectedPlatformCurrency=Currencies.Single(x=>x.Code==config.PlatformCurrency);
        CurrencyDisplayState.Current.Apply(config,config.PlatformCurrency);
    }
    private void ApplyShop(ShopCurrencyDisplay setting)
    {
        var enabled=setting.Configuration.Currencies.Where(x=>x.Enabled).ToList();
        if(!CurrencyOptions.SequenceEqual(enabled)){CurrencyOptions.Clear();foreach(var currency in enabled)CurrencyOptions.Add(currency);}
        _savedShopCode=setting.CurrencyCode;SelectedCurrency=CurrencyOptions.Single(x=>x.Code==setting.CurrencyCode);
        ShopCurrencyMode=setting.UsesPlatformDefault?"当前使用平台默认币种。":"当前使用店铺单独设定的币种。";
        CurrencyDisplayState.Current.Apply(setting.Configuration,setting.CurrencyCode,setting.ShopId);
    }
    private async Task LoadShopAsync(CancellationToken ct)
    {var result=await service.GetShopCurrencyDisplayAsync(CurrentShop.Id,ct);ct.ThrowIfCancellationRequested();ApplyShop(result);}
    public Task SelectCurrencyAsync(DisplayCurrency currency)
    {
        if(IsWorking||IsPlatform||CurrentShop is null||currency is null||currency.Code==_savedShopCode||!CurrencyOptions.Contains(currency))return Task.CompletedTask;
        return RunAsync(async ct=>
        {
            try{var result=await service.SetShopCurrencyDisplayAsync(CurrentShop.Id,currency.Code,ct);ct.ThrowIfCancellationRequested();ApplyShop(result);Message="店铺显示币种已更新。";}
            catch{SelectedCurrency=CurrencyOptions.FirstOrDefault(x=>x.Code==_savedShopCode);OnPropertyChanged(nameof(SelectedCurrency));throw;}
        });
    }
    [RelayCommand] private void AddCurrency(){if(!IsWorking&&IsPlatform)Currencies.Add(new());}
    [RelayCommand] private Task FetchLatestRatesAsync()=>RunAsync(async ct=>
    {
        if(!IsPlatform)return;
        var codes=Currencies.Select(x=>x.Code?.Trim().ToUpperInvariant()).Where(x=>!string.IsNullOrEmpty(x)).Distinct(StringComparer.Ordinal).ToArray();
        var result=await service.FetchLatestCurrencyRatesAsync(codes,ct);ct.ThrowIfCancellationRequested();
        var rates=result.Rates.ToDictionary(x=>x.Code,x=>x.Rate,StringComparer.Ordinal);
        if(result.BaseCurrency!="CNY"||!rates.TryGetValue("CNY",out var basis)||basis!=1||rates.Values.Any(x=>x<=0||x>100000000))throw new InvalidOperationException("获取的汇率数据无效，原有汇率未更改。");
        var changed=0;
        foreach(var row in Currencies)
            if(rates.TryGetValue(row.Code?.Trim().ToUpperInvariant()??"",out var rate)){row.Rate=rate.ToString(CultureInfo.CurrentCulture);changed++;}
        LatestRatesInfo=$"最近获取参考数据：{result.Source} · 发布日期 {result.RateDate:yyyy-MM-dd} · 基准 1 CNY。汇率仍可手动调整。";
        Message=$"已回填 {changed} 个币种的最新参考汇率，请核对并点击保存后生效。"+(result.MissingCurrencies.Count>0?$" 未提供汇率：{string.Join("、",result.MissingCurrencies)}，已保留原值。":"");
    });
    [RelayCommand] private void AddCommonCurrencies()
    {
        if(IsWorking||!IsPlatform)return;
        var existing=Currencies.Select(x=>x.Code?.Trim()??"").ToHashSet(StringComparer.OrdinalIgnoreCase);var added=0;
        foreach(var row in CommonDisplayCurrencies.Presets)
            if(existing.Add(row.Code)){Currencies.Add(new(){Code=row.Code,Name=row.Name,Symbol=row.Symbol,Rate="",DecimalPlaces=row.DecimalPlaces.ToString(),Enabled=false});added++;}
        Message=added==0?"常用币种已齐全，原有汇率已保留。":$"已补充 {added} 个常用币种，请填写汇率、启用并保存。";
    }
    [RelayCommand] private Task UsePlatformDefaultAsync()=>RunAsync(async ct=>
    {
        if(IsPlatform||CurrentShop is null)return;
        var result=await service.ResetShopCurrencyDisplayAsync(CurrentShop.Id,ct);ct.ThrowIfCancellationRequested();ApplyShop(result);Message="店铺已恢复使用平台默认显示币种。";
    });
    [RelayCommand] private void RemoveCurrency(CurrencyEditorRow row)
    {if(!IsWorking&&IsPlatform&&row is not null&&row.Code!="CNY")Currencies.Remove(row);}
    [RelayCommand] private Task SavePlatformAsync()=>RunAsync(async ct=>
    {
        if(!IsPlatform)return;
        var rows=new List<DisplayCurrency>();
        foreach(var row in Currencies)
        {
            var rate=0m;
            if((row.Enabled||!string.IsNullOrWhiteSpace(row.Rate))&&!decimal.TryParse(row.Rate,out rate)||!int.TryParse(row.DecimalPlaces,out var digits))throw new InvalidOperationException("请填写有效的汇率和显示小数位。");
            if(row.Enabled&&rate<=0)throw new InvalidOperationException($"请为 {row.Code} 填写大于零的汇率后再启用。");
            rows.Add(new(row.Code?.Trim().ToUpperInvariant()??"",row.Name?.Trim()??"",row.Symbol?.Trim()??"",rate,digits,row.Enabled));
        }
        var config=await service.SaveCurrencyDisplayAsync(new(_revision,SelectedPlatformCurrency?.Code?.Trim().ToUpperInvariant(),rows),ct);
        ct.ThrowIfCancellationRequested();
        LoadPlatform(config);Message="币种、汇率及平台显示币种已保存。";
    });
}
