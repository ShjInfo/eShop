using System.Globalization;
using ClientApp.UnitTests.Mocks;
using CommunityToolkit.Mvvm.ComponentModel;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.Views;
using eShop.CurrencyDisplay;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;

namespace ClientApp.UnitTests.ViewModels;

[TestClass,DoNotParallelize]
public sealed class CurrencySettingsTests
{
    [TestMethod]
    public void ProductPricePartsKeepConfiguredConversionAndCurrencyPrecision()
    {
        var state=CurrencyDisplayState.Current;var old=state.Configuration;var code=state.CurrencyCode;var shop=state.ShopId;
        try
        {
            state.Apply(Config(),"USD");
            var values=new object[]{100m,state.Revision};
            object Part(MoneyDisplayPart part)=>new MoneyConverter(part:part).Convert(values,typeof(string),null!,CultureInfo.CurrentCulture);
            Assert.AreEqual("$",Part(MoneyDisplayPart.Symbol));
            Assert.AreEqual(20m.ToString("F2",CultureInfo.CurrentCulture),Part(MoneyDisplayPart.Amount));
            Assert.AreEqual("USD",Part(MoneyDisplayPart.CurrencyCode));
            Assert.AreEqual(state.Format(100),Part(MoneyDisplayPart.Full));
            state.Apply(Config(),"JPY");
            Assert.AreEqual("JPY",Part(MoneyDisplayPart.CurrencyCode));
            Assert.AreEqual(2000m.ToString("F0",CultureInfo.CurrentCulture),Part(MoneyDisplayPart.Amount));
        }
        finally{state.Apply(old,code,shop);}
    }

    [TestMethod]
    public async Task LatestRatesFillDraftAndRetainManualEditingAndExistingValuesOnFailure()
    {
        var state=CurrencyDisplayState.Current;var old=state.Configuration;var code=state.CurrencyCode;var shop=state.ShopId;
        try
        {
            var service=new FakeService();var vm=new CurrencySettingsViewModel(service,service,new MockNavigationService());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"platform",true}});await vm.InitializeAsync();
            var dollar=vm.Currencies.Single(x=>x.Code=="USD");dollar.Name="美元手动名称";
            await vm.FetchLatestRatesCommand.ExecuteAsync(null);Assert.AreEqual(0.15m,decimal.Parse(dollar.Rate));Assert.AreEqual("美元手动名称",dollar.Name);Assert.IsTrue(dollar.Enabled);
            Assert.AreEqual(20m,decimal.Parse(vm.Currencies.Single(x=>x.Code=="JPY").Rate));StringAssert.Contains(vm.Message,"JPY");StringAssert.Contains(vm.LatestRatesInfo,"2026-11-06");
            Assert.IsNull(service.Saved);Assert.AreEqual(0.2m,state.Configuration.Currencies.Single(x=>x.Code=="USD").Rate);
            dollar.Rate="0.17";service.Fail=true;await vm.FetchLatestRatesCommand.ExecuteAsync(null);Assert.AreEqual("0.17",dollar.Rate);StringAssert.Contains(vm.Message,"保存失败");
            service.Fail=false;await vm.SavePlatformCommand.ExecuteAsync(null);Assert.AreEqual(0.17m,service.Saved!.Currencies.Single(x=>x.Code=="USD").Rate);
        }
        finally{state.Apply(old,code,shop);}
    }
    [TestMethod]
    public async Task ShopCurrencyPageUsesCurrentShopContextWithoutStoreSelector()
    {
        var oldDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        var state=CurrencyDisplayState.Current;var old=state.Configuration;var code=state.CurrencyCode;var shop=state.ShopId;
        try
        {
            var service=new FakeService();service.Directory.Add(new(99,"当前店铺","","",true));
            var vm=new CurrencySettingsViewModel(service,service,new MockNavigationService());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",99}});
            var page=new CurrencySettingsView(vm);await vm.InitializeAsync();Assert.AreEqual(99,vm.CurrentShop.Id);Assert.AreEqual(99,service.LastShop);Assert.IsTrue(vm.CanSelectCurrency);
            var pickers=Walk(page).OfType<Picker>().ToList();Assert.HasCount(2,pickers);Assert.IsFalse(pickers.Any(x=>x.ItemsSource is IEnumerable<ShopDirectoryEntry>));
            await vm.SelectCurrencyAsync(vm.CurrencyOptions.Single(x=>x.Code=="EUR"));Assert.AreEqual(99,service.LastShop);Assert.AreEqual(99,state.ShopId);
            var missing=new CurrencySettingsViewModel(service,service,new MockNavigationService());missing.ApplyQueryAttributes(new Dictionary<string,object>{{"shopId",77}});await missing.InitializeAsync();
            Assert.IsNull(missing.CurrentShop);Assert.IsFalse(missing.CanSelectCurrency);Assert.AreEqual(99,service.LastShop);StringAssert.Contains(missing.Message,"先进入");
        }
        finally{state.Apply(old,code,shop);DispatcherProvider.SetCurrent(oldDispatcher);}
    }
    private static IEnumerable<Microsoft.Maui.IVisualTreeElement> Walk(Microsoft.Maui.IVisualTreeElement root)
        =>new[]{root}.Concat(root.GetVisualChildren().SelectMany(Walk));
    [TestMethod]
    public async Task CommonCurrencyPresetsPreserveExistingRatesAndRequireRateBeforeEnabling()
    {
        var state=CurrencyDisplayState.Current;var old=state.Configuration;var code=state.CurrencyCode;var shop=state.ShopId;
        try
        {
            var service=new FakeService();var vm=new CurrencySettingsViewModel(service,service,new MockNavigationService());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"platform",true}});await vm.InitializeAsync();
            vm.AddCommonCurrenciesCommand.Execute(null);Assert.HasCount(11,vm.Currencies);Assert.AreEqual("0.2",vm.Currencies.Single(x=>x.Code=="USD").Rate);
            var hkd=vm.Currencies.Single(x=>x.Code=="HKD");Assert.IsFalse(hkd.Enabled);Assert.AreEqual("",hkd.Rate);
            vm.AddCommonCurrenciesCommand.Execute(null);Assert.HasCount(11,vm.Currencies);Assert.AreEqual("USD",vm.SelectedPlatformCurrency.Code);
            await vm.SavePlatformCommand.ExecuteAsync(null);Assert.AreEqual(0m,service.Saved!.Currencies.Single(x=>x.Code=="HKD").Rate);
            var previous=service.Saved;hkd=vm.Currencies.Single(x=>x.Code=="HKD");hkd.Enabled=true;
            await vm.SavePlatformCommand.ExecuteAsync(null);Assert.AreSame(previous,service.Saved);Assert.IsFalse(string.IsNullOrWhiteSpace(vm.Message));
            hkd.Rate="1.1";vm.Currencies.Single(x=>x.Code=="USD").Rate="0.3";await vm.SavePlatformCommand.ExecuteAsync(null);
            Assert.AreEqual(1.1m,service.Saved!.Currencies.Single(x=>x.Code=="HKD").Rate);Assert.IsTrue(service.Saved.Currencies.Single(x=>x.Code=="HKD").Enabled);Assert.AreEqual(0.3m,service.Saved.Currencies.Single(x=>x.Code=="USD").Rate);
        }
        finally{state.Apply(old,code,shop);}
    }
    private static CurrencyDisplayConfiguration Config()=>new(5,"CNY","USD",[new("CNY","人民币","¥",1,2,true),new("USD","美元","$",0.2m,2,true),new("EUR","欧元","€",0.25m,2,true),new("JPY","日元","¥",20,0,true)]);
    [TestMethod]
    public void MoneyBindingsUpdateCurrencyAndRoundTripEditedPricesWithoutMutatingOriginals()
    {
        var oldDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        var state=CurrencyDisplayState.Current;var original=state.Configuration;var originalCode=state.CurrencyCode;var originalShop=state.ShopId;var oldCulture=CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("en-US");state.Apply(Config(),"CNY");
            var draft=new Draft{Price="100.33"};var label=new Label{BindingContext=draft};var entry=new Entry{BindingContext=draft};
            label.SetBinding(Label.TextProperty,new MoneyExtension{Path="Price"}.ProvideValue(null!));entry.SetBinding(Entry.TextProperty,new MoneyExtension{Path="Price",Edit=true}.ProvideValue(null!));
            Assert.AreEqual("100.33",entry.Text);state.Apply(Config(),"USD",12);
            Assert.AreEqual("USD $20.07",label.Text);Assert.AreEqual("20.07",entry.Text);Assert.AreEqual("100.33",draft.Price);
            var item=new eShop.ClientApp.Models.Catalog.CatalogItem{Price=100.33m};var numericEntry=new Entry{BindingContext=item};
            numericEntry.SetBinding(Entry.TextProperty,new MoneyExtension{Path="Price",Edit=true}.ProvideValue(null!));
            Assert.AreEqual("20.07",numericEntry.Text);Assert.AreEqual(100.33m,item.Price);numericEntry.Text="30.00";Assert.AreEqual(150m,item.Price);
            entry.Text="30.00";Assert.AreEqual(150m,decimal.Parse(draft.Price));state.Apply(Config(),"JPY",12);
            Assert.AreEqual("JPY ¥3,000",label.Text);Assert.AreEqual("3000",entry.Text);Assert.AreEqual(150m,decimal.Parse(draft.Price));
            Assert.AreEqual(5m,CurrencyDisplayMath.Convert(4,"USD","EUR",Config()));
            Assert.AreEqual(0m,CurrencyDisplayMath.Convert(0,"CNY","JPY",Config()));
            Assert.ThrowsExactly<InvalidOperationException>(()=>CurrencyDisplayMath.Convert(10,"XXX","USD",Config()));
            var numeric=new MoneyConverter(true).ConvertBack("2000",[typeof(decimal),typeof(long)],null!,CultureInfo.CurrentCulture);
            Assert.AreEqual(100m,numeric[0]);
            state.Apply(Config(),"USD");
            var fromOrder=new MoneyConverter().Convert([10m,0L,"EUR"],typeof(string),null!,CultureInfo.CurrentCulture);Assert.AreEqual("USD $8.00",fromOrder);
        }
        finally{state.Apply(original,originalCode,originalShop);CultureInfo.CurrentCulture=oldCulture;DispatcherProvider.SetCurrent(oldDispatcher);}
    }
    [TestMethod]
    public async Task ShopPickerSavesImmediatelyDefaultsToPlatformAndRollsBackFailures()
    {
        var oldDispatcher=DispatcherProvider.Current;DispatcherProvider.SetCurrent(new TestDispatcherProvider());
        var state=CurrencyDisplayState.Current;var old=state.Configuration;var code=state.CurrencyCode;var shop=state.ShopId;
        try
        {
            var service=new FakeService();var vm=new CurrencySettingsViewModel(service,service,new MockNavigationService());var page=new CurrencySettingsView(vm);
            await vm.InitializeAsync();Assert.AreEqual("USD",vm.SelectedCurrency.Code);Assert.AreEqual(0,service.Sets);StringAssert.Contains(vm.ShopCurrencyMode,"平台默认");
            var picker=page.FindByName<Picker>("ShopCurrencyPicker");picker.SelectedItem=vm.CurrencyOptions.Single(x=>x.Code=="EUR");
            Assert.AreEqual(1,service.Sets);Assert.AreEqual("EUR",state.CurrencyCode);Assert.AreEqual(12,state.ShopId);StringAssert.Contains(vm.Message,"已更新");
            service.Fail=true;picker.SelectedItem=vm.CurrencyOptions.Single(x=>x.Code=="CNY");Assert.AreEqual("EUR",((DisplayCurrency)picker.SelectedItem).Code);Assert.AreEqual("EUR",state.CurrencyCode);StringAssert.Contains(vm.Message,"保存失败");
            service.Fail=false;await vm.UsePlatformDefaultCommand.ExecuteAsync(null);Assert.AreEqual("USD",state.CurrencyCode);Assert.IsNull(service.Override);StringAssert.Contains(vm.ShopCurrencyMode,"平台默认");
            service.Configuration=Config() with{PlatformCurrency="JPY"};await vm.RefreshCommand.ExecuteAsync(null);Assert.AreEqual("JPY",vm.SelectedCurrency.Code);Assert.AreEqual("JPY",state.CurrencyCode);
        }
        finally{state.Apply(old,code,shop);DispatcherProvider.SetCurrent(oldDispatcher);}
    }
    [TestMethod]
    public async Task PlatformEditorSavesCurrenciesAndDefaultTogetherAndKeepsDraftOnFailure()
    {
        var state=CurrencyDisplayState.Current;var old=state.Configuration;var code=state.CurrencyCode;var shop=state.ShopId;
        try
        {
            var service=new FakeService();var vm=new CurrencySettingsViewModel(service,service,new MockNavigationService());vm.ApplyQueryAttributes(new Dictionary<string,object>{{"platform",true}});
            await vm.InitializeAsync();vm.SelectedPlatformCurrency=vm.Currencies.Single(x=>x.Code=="EUR");vm.Currencies.Single(x=>x.Code=="EUR").Rate="0.3";
            await vm.SavePlatformCommand.ExecuteAsync(null);Assert.AreEqual(5L,service.Saved!.Revision);Assert.AreEqual("EUR",service.Saved.PlatformCurrency);Assert.AreEqual("EUR",state.CurrencyCode);Assert.AreEqual(0.3m,service.Saved.Currencies.Single(x=>x.Code=="EUR").Rate);
            service.Fail=true;vm.Currencies.Single(x=>x.Code=="EUR").Name="未保存名称";await vm.SavePlatformCommand.ExecuteAsync(null);StringAssert.Contains(vm.Message,"保存失败");Assert.AreEqual("未保存名称",vm.Currencies.Single(x=>x.Code=="EUR").Name);
        }
        finally{state.Apply(old,code,shop);}
    }
    [TestMethod]
    public void CurrencyNavigationRespectsShopAndPlatformRoles()
    {
        var nav=new AdminNavigationViewModel();nav.ConfigureAccess(false,true);var group=nav.MenuItems.Single(x=>x.Key==AdminNavigationViewModel.ShopGroupKey);
        Assert.AreEqual("店铺装修",group.Title);Assert.AreEqual("货币设定",group.Children.Single(x=>x.Key=="shop-currency").Title);Assert.AreEqual("CurrencySettings",nav.Select("shop-currency")!.Route);Assert.IsNull(nav.Select("currencies"));
        nav.ConfigureAccess(true,false);Assert.AreEqual("CurrencySettings?platform=true",nav.Select("currencies")!.Route);Assert.IsNull(nav.Select("shop-currency"));
    }
    private sealed class Draft:ObservableObject
    {private string _price="";public string Price{get=>_price;set=>SetProperty(ref _price,value);}}
    private sealed class FakeService:ICurrencySettingsService,IShopWorkspaceService
    {
        public CurrencyDisplayConfiguration Configuration=Config();public string? Override;public int Sets;public bool Fail;public SaveCurrencyDisplay? Saved;
        public Task<LatestCurrencyRates> FetchLatestCurrencyRatesAsync(string[] codes,CancellationToken ct)
        {
            if(Fail)throw new InvalidOperationException("保存失败");
            return Task.FromResult(new LatestCurrencyRates("测试参考源","CNY",new(2026,11,6),DateTimeOffset.UtcNow,[new("CNY",1),new("USD",0.15m),new("EUR",0.125m)],["JPY"]));
        }
        public List<ShopDirectoryEntry> Directory=[new(12,"本店","","",true)];public int LastShop;
        public Task<CurrencyDisplayConfiguration> GetCurrencyDisplayAsync(CancellationToken ct)=>Task.FromResult(Configuration);
        public Task<CurrencyDisplayConfiguration> SaveCurrencyDisplayAsync(SaveCurrencyDisplay request,CancellationToken ct)
        {if(Fail)throw new InvalidOperationException("保存失败");Saved=request;Configuration=new(request.Revision+1,"CNY",request.PlatformCurrency,request.Currencies);return Task.FromResult(Configuration);}
        public Task<ShopCurrencyDisplay> GetShopCurrencyDisplayAsync(int shopId,CancellationToken ct)
        {LastShop=shopId;return Task.FromResult(new ShopCurrencyDisplay(shopId,Override??Configuration.PlatformCurrency,Configuration,Override is null));}
        public Task<ShopCurrencyDisplay> SetShopCurrencyDisplayAsync(int shopId,string value,CancellationToken ct)
        {if(Fail)throw new InvalidOperationException("保存失败");Override=value;Sets++;return GetShopCurrencyDisplayAsync(shopId,ct);}
        public Task<ShopCurrencyDisplay> ResetShopCurrencyDisplayAsync(int shopId,CancellationToken ct){Override=null;return GetShopCurrencyDisplayAsync(shopId,ct);}
        public Task<List<ShopDirectoryEntry>> GetStoreDirectoryAsync(bool owned,CancellationToken ct)=>Task.FromResult(Directory.ToList());
        public Task<ShopProductPage> GetStoreProductsAsync(int shopId,bool management,int page,string search,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ShopProduct> SaveStoreProductAsync(int shopId,ShopProduct product,CancellationToken ct)=>throw new NotSupportedException();
        public Task DeleteStoreProductAsync(int shopId,int productId,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class TestDispatcherProvider:IDispatcherProvider{public IDispatcher GetForCurrentThread()=>new TestDispatcher();}
    private sealed class TestDispatcher:IDispatcher
    {
        public bool IsDispatchRequired=>false;public bool Dispatch(Action action){action();return true;}public bool DispatchDelayed(TimeSpan delay,Action action){action();return true;}
        public IDispatcherTimer CreateTimer()=>throw new NotSupportedException();
    }
}
