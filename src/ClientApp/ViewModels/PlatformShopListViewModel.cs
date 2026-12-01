using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;

namespace eShop.ClientApp.ViewModels;

public partial class PlatformShopListViewModel(IShopManagementService service, INavigationService navigation,IShopRegistrationService initialization=null,IDialogService dialogs=null) : ViewModelBase(navigation)
{
    private CancellationTokenSource _lifetime = new();
    private List<ManagedShop> _allShops=[];
    public ObservableCollection<ShopDistrictFilter> DistrictFilters {get;}=[new(null,"全部小区"),new(null,"未分配小区",true)];
    [ObservableProperty] private ShopDistrictFilter _selectedDistrictFilter=new(null,"全部小区");
    [ObservableProperty] private string _filterSummary="";
    partial void OnSelectedDistrictFilterChanged(ShopDistrictFilter value)=>ApplyDistrictFilter();
    private void ApplyDistrictFilter()
    {
        var filter=SelectedDistrictFilter;
        var rows=_allShops.Where(x=>filter?.Unassigned==true?!x.CommunityDistrictId.HasValue:filter?.Id is Guid id?x.CommunityDistrictId==id:true);
        Shops.Clear();foreach(var row in rows)Shops.Add(row);
        FilterSummary=$"{filter?.Name??"全部小区"} · 共 {Shops.Count} 家店铺";
    }
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isInitializing;
    [ObservableProperty] private string _message="";
    [RelayCommand(AllowConcurrentExecutions=false)]
    private async Task InitializeShopAsync(ManagedShop shop)
    {
        if(IsLoading||IsInitializing||shop?.CanInitialize!=true)return;
        IsInitializing=true;ErrorMessage=Message="";
        var ct=_lifetime.Token;
        try
        {
            if(initialization is null||dialogs is null)throw new InvalidOperationException("初始化服务尚未配置。");
            // Check the current authorization, hosting and disabled state before offering initialization.
            var current=await service.GetManagedShopAsync(shop.Id,ct);
            if(!current.CanInitialize){await RefreshAsync();Message="店铺状态已变化，请查看最新状态。";return;}
            var result=await ShopInitialization.ConfirmAndStartAsync(current.Id,current.Name,initialization,dialogs,ct);
            if(result is null){Message=ShopInitialization.DeferredMessage;return;}
            var updated=await service.GetManagedShopAsync(shop.Id,ct);
            ct.ThrowIfCancellationRequested();
            if(result.DatabaseProvisioningStatus==1&&updated.DatabaseProvisioningStatus is 0 or 3)
                updated=updated with{DatabaseProvisioningStatus=1};
            var index=_allShops.FindIndex(x=>x.Id==shop.Id);
            if(index>=0){_allShops[index]=updated;ApplyDistrictFilter();}
            Message=result.DatabaseProvisioningStatus==1?"店铺装修包初始化已启动，请稍后刷新查看结果。":result.StatusText;
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception ex){ErrorMessage=ex is HttpRequestException or TaskCanceledException
            ?"初始化结果尚未确认，请刷新店铺列表核实后再操作。":ex.Message;}
        finally{IsInitializing=false;}
    }
    [ObservableProperty] private string _errorMessage = "";
    public ObservableCollection<ManagedShop> Shops { get; } = new();
    public override async Task InitializeAsync()
    {
        if (_lifetime.IsCancellationRequested) { _lifetime.Dispose(); _lifetime = new(); }
        await RefreshAsync();
    }
    public void Stop() => _lifetime.Cancel();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        ErrorMessage = "";
        var ct = _lifetime.Token;
        try
        {
            var rowsTask=service.GetManagedShopsAsync(ct);var districtsTask=service.GetShopDistrictOptionsAsync(ct);
            await Task.WhenAll(rowsTask,districtsTask);
            var rows=await rowsTask;var districts=await districtsTask;
            ct.ThrowIfCancellationRequested();
            _allShops=rows;
            var previous=SelectedDistrictFilter;
            DistrictFilters.Clear();DistrictFilters.Add(new(null,"全部小区"));DistrictFilters.Add(new(null,"未分配小区",true));
            foreach(var district in districts.Concat(rows.Where(x=>x.CommunityDistrictId.HasValue).Select(x=>new ShopDistrictOption(x.CommunityDistrictId!.Value,x.CommunityDistrictName??"未命名小区",true))).DistinctBy(x=>x.Id).OrderBy(x=>x.Name))
                DistrictFilters.Add(new(district.Id,district.Name+(district.Active?"":"（已暂停）")));
            SelectedDistrictFilter=DistrictFilters.FirstOrDefault(x=>x.Id==previous?.Id&&x.Unassigned==(previous?.Unassigned??false))??DistrictFilters[0];
            ApplyDistrictFilter();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { ErrorMessage = ex is HttpRequestException or TaskCanceledException ? "店铺列表加载失败，请检查网络后点击刷新。" : ex.Message; }
        finally { IsLoading = false; }
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task OpenDetailsAsync(ManagedShop shop)
    {
        if (shop is null) return;
        try
        {
            if (shop.Id <= 0 && shop.ApplicationId.HasValue)
                await NavigationService.NavigateToAsync("ShopApplicationReview", new Dictionary<string, object> { ["applicationId"] = shop.ApplicationId.Value });
            else
                await NavigationService.NavigateToAsync("PlatformShopDetail", new Dictionary<string, object> { ["shopId"] = shop.Id });
        }
        catch (Exception) { ErrorMessage = "店铺详情打开失败，请重试。"; }
    }

    [RelayCommand(AllowConcurrentExecutions=false)]
    private async Task PrimaryActionAsync(ManagedShop shop)
    {
        if(shop is null||IsLoading||IsInitializing)return;
        ErrorMessage="";
        try
        {
            if(shop.CanReview)
                await NavigationService.NavigateToAsync("ShopApplicationReview",
                    new Dictionary<string,object>{["applicationId"]=shop.ApplicationId.Value});
            else if(shop.CanInitialize)
                await InitializeShopAsync(shop);
            else if(shop.CanViewInitialization)
                await NavigationService.NavigateToAsync("ShopRegistration",
                    new Dictionary<string,object>{["shopId"]=shop.Id});
        }
        catch(Exception){ErrorMessage="店铺操作打开失败，请刷新列表后重试。";}
    }
}
