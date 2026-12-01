using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.Community;

namespace eShop.ClientApp;

public partial class AppShell
{
    public bool IsCommunityCaptain {get;private set;}
    public bool IsPlatformFinance { get; private set; }
    public bool CanMaintain=>IsPlatformAdmin||IsPlatformFinance||IsCommunityCaptain;
    private void FinanceAccess(bool value)
    {
        if (IsPlatformFinance == value) return;
        IsPlatformFinance = value;
        OnPropertyChanged(nameof(IsPlatformFinance));
        OnPropertyChanged(nameof(CanMaintain));
    }
    private CustomerContext.Scope _maintenanceAccount;
    private CancellationTokenSource _maintenanceRequest=new();
    private Task _maintenanceRefresh=Task.CompletedTask;
    private DateTimeOffset _nextMaintenanceRefresh;
    private void CaptainAccess(bool value)
    {
        if(IsCommunityCaptain==value)return;
        IsCommunityCaptain=value;OnPropertyChanged(nameof(IsCommunityCaptain));OnPropertyChanged(nameof(CanMaintain));
    }
    private void ClearCommunityMaintenance()
    {
        _maintenanceRequest.Cancel();_maintenanceAccount=null;_nextMaintenanceRefresh=default;CaptainAccess(false);FinanceAccess(false);
    }
    internal Task RefreshMaintenanceAccessAsync(bool force=false)
    {
        var services=Handler?.MauiContext?.Services??Application.Current?.Handler?.MauiContext?.Services;
        var customers=services?.GetService<CustomerContext>();var service=services?.GetService<ShopRegistrationService>();
        if(customers is null||service is null)return Task.CompletedTask;
        var account=customers.Current.Scope;
        if(account!=_maintenanceAccount)
        {
            _maintenanceRequest.Cancel();_maintenanceRequest.Dispose();_maintenanceRequest=new();
            _maintenanceAccount=account;_maintenanceRefresh=Task.CompletedTask;_nextMaintenanceRefresh=default;CaptainAccess(false);FinanceAccess(false);
        }
        if(!account.IsAuthenticated){CaptainAccess(false);FinanceAccess(false);return Task.CompletedTask;}
        if(!_maintenanceRefresh.IsCompleted)return _maintenanceRefresh;
        if(!force&&DateTimeOffset.UtcNow<_nextMaintenanceRefresh)return Task.CompletedTask;
        _nextMaintenanceRefresh=DateTimeOffset.UtcNow.AddSeconds(10);
        return _maintenanceRefresh=LoadMaintenanceAccess(service,customers,account,_maintenanceRequest.Token);
    }
    private async Task LoadMaintenanceAccess(ShopRegistrationService service,CustomerContext customers,CustomerContext.Scope account,CancellationToken ct)
    {
        try
        {
            var access=await service.CommunityAsync<CommunityAccess>("/access",ct);
            ct.ThrowIfCancellationRequested();if(!customers.IsCurrent(account))return;
            SetPlatformAdmin(access.Admin);CaptainAccess(access.Captain);FinanceAccess(access.Admin || access.Finance);
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(customers.IsCurrent(account)){CaptainAccess(false);FinanceAccess(false);}}
    }
}
