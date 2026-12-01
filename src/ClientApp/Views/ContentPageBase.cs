using System.ComponentModel;
using eShop.ClientApp.Services.Feedback;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.Services.Theme;
using eShop.ClientApp.ViewModels.Base;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views;

public abstract class ContentPageBase : ContentPage
{
    private bool _feedbackOverlayAttached;
    private IUserFeedbackService _feedbackService = null!;
    private INotifyPropertyChanged _currencyModel;
    private int _currencyLoadVersion;
    private int _appearanceVersion;

    public ContentPageBase()
    {
        NavigationPage.SetBackButtonTitle(this, string.Empty);
    }

    protected virtual bool InitializeViewModelOnAppearing => true;
    protected virtual bool RefreshCurrencyOnAppearing => true;
    protected override bool OnBackButtonPressed() => TaskPageNavigation.HandleSystemBack(this) || base.OnBackButtonPressed();

    protected override async void OnAppearing()
    {
        PageContextHeader.Ensure(this);
        base.OnAppearing();
        var appearanceVersion=++_appearanceVersion;

        AttachFeedbackOverlay();

        try
        {
            if (InitializeViewModelOnAppearing && BindingContext is IViewModelBase viewModel)
                await viewModel.InitializeAsyncCommand.ExecuteAsync(null);
            if (appearanceVersion != _appearanceVersion || !RefreshCurrencyOnAppearing) return;
            if(_currencyModel is not null)_currencyModel.PropertyChanged-=OnCurrencyScopeChanged;
            _currencyModel=BindingContext as INotifyPropertyChanged;
            if(_currencyModel is not null)_currencyModel.PropertyChanged+=OnCurrencyScopeChanged;
            await RefreshDisplayCurrencyAsync();
        }
        catch (Exception ex)
        {
            try
            {
                var services=Handler?.MauiContext?.Services;
                var errors=services?.GetService<eShop.ClientApp.Services.Diagnostics.ClientErrorLogStore>();
                if(errors is not null)await errors.AddAsync(ex,$"Page.Initialize.{GetType().Name}");
            }
            catch{}
            System.Diagnostics.Debug.WriteLine($"Failed to initialize {GetType().Name}: {ex}");
        }
    }

    protected override void OnDisappearing()
    {
        TaskPageNavigation.Restore(this);
        _currencyLoadVersion++;
        _appearanceVersion++;
        if(_currencyModel is not null)_currencyModel.PropertyChanged-=OnCurrencyScopeChanged;
        _currencyModel=null;
        // Feedback belongs to the page operation that produced it. Clear the
        // shared queue when navigating away so a message from ProfileView does
        // not reappear over RegistrationView or another destination.
        if (_feedbackOverlayAttached)
            _feedbackService.Clear();
        base.OnDisappearing();
    }

    private async void OnCurrencyScopeChanged(object sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName=="CurrentShop")await RefreshDisplayCurrencyAsync();
    }
    private async Task RefreshDisplayCurrencyAsync()
    {
        if(this is CurrencySettingsView)return;
        var services=Handler?.MauiContext?.Services??Application.Current?.Handler?.MauiContext?.Services;
        var currency=services?.GetService<ICurrencySettingsService>();if(currency is null)return;
        var version=++_currencyLoadVersion;
        using var currencyTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var currencyToken=currencyTimeout.Token;
        try
        {
            int? shopId=BindingContext switch
            {
                ShopWorkspaceViewModel vm when vm.CurrentShop?.CanManage==true&&vm.IsCustomerBrowse==false=>vm.CurrentShop.Id,
                ShopProductMetadataViewModel vm=>vm.CurrentShop?.Id,
                ShopSuppliersViewModel vm=>vm.CurrentShop?.Id,
                ShopCouponsViewModel vm=>vm.CurrentShop?.Id,
                ShopPromotionsViewModel vm=>vm.CurrentShop?.Id,
                CatalogItemViewModel vm=>vm.DetailShopId,
                ShopBundlesViewModel vm=>vm.CurrentShop?.Id,
                _=>null
            };
            if(shopId is null&&(this is AdminView||this is ShopManagementView||this is ProductManagementView||this is ProductEditorView)&&(Shell.Current as AppShell)?.IsShopAdmin==true&&(Shell.Current as AppShell)?.IsPlatformAdmin!=true)
            {
                shopId=CurrencyDisplayState.Current.LastShopId;
                if(shopId is null&&services.GetService<IShopWorkspaceService>() is {} stores)
                {var shops=await stores.GetStoreDirectoryAsync(true,currencyToken);if(shops.Count==1)shopId=shops[0].Id;}
            }
            if(shopId.HasValue)
            {
                var result=await currency.GetShopCurrencyDisplayAsync(shopId.Value,currencyToken);
                if(version==_currencyLoadVersion)CurrencyDisplayState.Current.Apply(result.Configuration,result.CurrencyCode,shopId);
            }
            else
            {
                var result=await currency.GetCurrencyDisplayAsync(currencyToken);
                if(version==_currencyLoadVersion)CurrencyDisplayState.Current.Apply(result,result.PlatformCurrency);
            }
        }
        catch(Exception ex)
        {
            if(version==_currencyLoadVersion)
            {
                CurrencyDisplayState.Current.UseBaseFallback();
                System.Diagnostics.Debug.WriteLine($"货币配置加载失败，暂以 CNY 显示：{ex.Message}");
            }
        }
    }

    private void AttachFeedbackOverlay()
    {
        if (_feedbackOverlayAttached || Content is null)
            return;

        var services = Handler?.MauiContext?.Services ?? Application.Current?.Handler?.MauiContext?.Services;
        var feedbackService = services?.GetService<IUserFeedbackService>();
        if (feedbackService is null)
            return;

        _feedbackService = feedbackService;
        var originalContent = Content;
        var root = new Grid();
        root.Children.Add(originalContent);
        root.Children.Add(new FeedbackOverlayView(new FeedbackOverlayViewModel(feedbackService)));
        Content = root;
        _feedbackOverlayAttached = true;
    }
}
