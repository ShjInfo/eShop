namespace eShop.ClientApp.Views;

public partial class ShopApplicationResultView : ContentPageBase
{
    private readonly eShop.ClientApp.Services.Shops.IShopApplicationService _service;
    public ShopApplicationResultView(ShopApplicationStatusViewModel viewModel, eShop.ClientApp.Services.Shops.IShopApplicationService service)
    {
        _service = service;
        BindingContext = viewModel;
        InitializeComponent();
        TaskPageNavigation.Attach(this);
    }

    private async void OnViewImageClicked(object sender, EventArgs e)
    {
        if (sender is Button button && button.BindingContext is eShop.ClientApp.Models.Shops.ShopApplicationSummary application)
            await ShopApplicationImageViewer.OpenAsync(this,_service,application.Id,button);
    }
    private async void OnViewAgreementArchiveClicked(object sender,EventArgs e)
    {
        if (sender is Button button && button.BindingContext is eShop.ClientApp.Models.Shops.ShopApplicationSummary application)
            await ShopAgreementArchiveViewer.OpenAsync(this,_service,application.Id,button);
    }

    private bool _downloading;
    private async void OnOpenStoreClicked(object sender,EventArgs e)
    {
        if(sender is not Button button||button.BindingContext is not Models.Shops.ShopApplicationSummary application||application.ShopId is not {} id)return;
        if(BindingContext is ShopApplicationStatusViewModel vm)
            await vm.NavigationService.NavigateToAsync("ShopWorkspace",new Dictionary<string,object>{{"manage",true},{"shopId",id}});
    }
    private async void OnCheckHostedServiceClicked(object sender,EventArgs e)
    {
        if(sender is not Button button||button.BindingContext is not Models.Shops.ShopApplicationSummary application||application.ShopId is not {} id)return;
        button.IsEnabled=false;
        try
        {
            if(_service is not Services.Shops.IHostedShopService hosted)throw new InvalidOperationException("店铺服务尚未配置。");
            await hosted.CheckHostedShopAsync(id,CancellationToken.None);
            await DisplayAlertAsync("店铺服务","本店服务连接正常，数据库及店铺身份检查通过。","确定");
        }
        catch(Exception ex){await DisplayAlertAsync("店铺服务",ex.Message,"确定");}
        finally{button.IsEnabled=true;}
    }
    private async void OnDownloadCommonClicked(object sender,EventArgs e)
    {
        if(_downloading||sender is not Button button)return;
        _downloading=true;button.IsEnabled=false;
        try
        {
            if(_service is not Services.Shops.IShopInstallationService files)throw new InvalidOperationException("安装包服务尚未配置。");
            var file=await files.DownloadCommonInstallationAsync(CancellationToken.None);
            using var stream=File.OpenRead(file.Path);
            var saved=await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(file.FileName,stream,CancellationToken.None);
            if(!saved.IsSuccessful){if(saved.Exception is not null)throw saved.Exception;return;}
            await DisplayAlertAsync("通用安装包已保存",(file.FromCache?"已复用本机缓存，无需重新下载。":"")+"此包可供所有店铺共用。完整解压后，另行领取本店配置文件；运行 Install.cmd 并选择该配置即可安装。","确定");
        }
        catch(Exception ex){await DisplayAlertAsync("下载通用安装包",ex is HttpRequestException?"下载连接失败，请重试。":ex.Message,"确定");}
        finally{_downloading=false;button.IsEnabled=true;}
    }
    private async void OnDownloadConfigurationClicked(object sender,EventArgs e)
    {
        if(_downloading||sender is not Button button||button.BindingContext is not Models.Shops.ShopApplicationSummary a||!a.CanDownloadInstallation)return;
        if(!await DisplayAlertAsync("领取本店配置","配置只供本店使用，含专属代理凭据。重新领取会使本店旧代理凭据失效；下载通用安装包不会更新凭据。是否继续？","领取配置","取消"))return;
        _downloading=true;button.IsEnabled=false;
        try
        {
            if(_service is not Services.Shops.IShopInstallationService files)throw new InvalidOperationException("安装包服务尚未配置。");
            var file=await files.DownloadInstallationConfigurationAsync(a.Id,CancellationToken.None);
            using var stream=new MemoryStream(file.Content,false);
            var saved=await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(file.FileName,stream,CancellationToken.None);
            if(!saved.IsSuccessful){if(saved.Exception is not null)throw saved.Exception;return;}
            await DisplayAlertAsync("本店配置已保存","请使用对应版本的通用安装包。运行解压后的 Install.cmd，选择刚保存的本店配置文件。配置文件请勿转给他人。","确定");
            if(BindingContext is ShopApplicationStatusViewModel vm)await vm.InitializeAsync();
        }
        catch(Exception ex){await DisplayAlertAsync("领取本店配置",ex is HttpRequestException?"连接失败，请重试。":ex.Message,"确定");}
        finally{_downloading=false;button.IsEnabled=true;}
    }

    protected override void OnDisappearing()
    {
        (BindingContext as ShopApplicationStatusViewModel)?.Stop();
        base.OnDisappearing();
    }
}
