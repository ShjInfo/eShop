using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;
using Microsoft.Extensions.Logging;

namespace eShop.ClientApp.ViewModels;

public partial class PlatformCustomerListViewModel(ICustomerManagementService service, INavigationService navigation,ILogger<PlatformCustomerListViewModel> logger=null) : ViewModelBase(navigation),IPagedListViewModel
{
    private const int PageSize=50;
    private CancellationTokenSource _lifetime = new();
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage = "";
    [ObservableProperty] private bool _showEmpty;
    [ObservableProperty] private int _page=1;
    [ObservableProperty] private int _totalCount;
    public ObservableCollection<PlatformCustomerRowViewModel> Customers { get; } = new();
    public int PageCount=>Math.Max(1,(TotalCount-1)/PageSize+1);
    public string PageText=>$"共 {TotalCount} 位客户 · 第 {Page} / {PageCount} 页";
    public bool CanPrevious=>!IsLoading&&Page>1;
    public bool CanNext=>!IsLoading&&Page<PageCount;

    public override async Task InitializeAsync()
    {
        if (_lifetime.IsCancellationRequested) { _lifetime.Dispose(); _lifetime = new(); }
        await LoadAsync(1);
    }

    public void Stop() => _lifetime.Cancel();

    [RelayCommand] private Task RefreshAsync()=>LoadAsync(1);
    [RelayCommand(CanExecute=nameof(CanPrevious))] private Task PreviousAsync()=>LoadAsync(Page-1);
    [RelayCommand(CanExecute=nameof(CanNext))] private Task NextAsync()=>LoadAsync(Page+1);
    partial void OnIsLoadingChanged(bool value)=>NotifyPaging();
    private void NotifyPaging()
    {
        OnPropertyChanged(nameof(PageText));OnPropertyChanged(nameof(CanPrevious));OnPropertyChanged(nameof(CanNext));
        PreviousCommand.NotifyCanExecuteChanged();NextCommand.NotifyCanExecuteChanged();
    }

    private async Task LoadAsync(int page)
    {
        if (IsLoading) return;
        IsLoading = true;
        ErrorMessage = "";
        ShowEmpty = false;
        var ct = _lifetime.Token;
        try
        {
            var result = await service.GetCustomersAsync(page,PageSize,ct);
            ct.ThrowIfCancellationRequested();
            // A refresh can shrink the available page range; retain a valid current page.
            var lastPage=Math.Max(1,(result.TotalCount-1)/PageSize+1);
            if(result.Page>lastPage)result=await service.GetCustomersAsync(lastPage,PageSize,ct);
            ct.ThrowIfCancellationRequested();
            Customers.Clear();
            foreach (var row in result.Items) Customers.Add(new(row,service,()=>_lifetime.Token));
            Page=result.Page;TotalCount=result.TotalCount;ShowEmpty=Customers.Count==0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger?.LogError(ex,"客户列表加载失败");
            ErrorMessage = ex is HttpRequestException or TaskCanceledException
                ? "客户列表加载失败，请检查网络后点击刷新。" : ex.Message;
        }
        finally { IsLoading = false; }
    }
}

public partial class PlatformCustomerRowViewModel:ObservableObject
{
    private readonly ICustomerManagementService _service;
    private readonly Func<CancellationToken> _token;
    private Guid _operationId=Guid.NewGuid();
    public PlatformCustomerSummary Customer{get;private set;}
    public Task<CustomerRoleEditor> GetRoleEditorAsync()=>_service.GetCustomerRoleEditorAsync(Customer.Id,_token());
    public async Task SaveRolesAsync(CustomerRolesChange input)
    {
        var ct=_token();var result=await _service.SaveCustomerRolesAsync(Customer.Id,input,ct);ct.ThrowIfCancellationRequested();
        var roles=result.Roles.AsEnumerable();
        if(Customer.Roles.Contains("CommunityCaptains"))roles=roles.Append("CommunityCaptains");
        Customer=Customer with{Roles=roles.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()};
        OnPropertyChanged(nameof(Customer));OnPropertyChanged(nameof(RolesText));OnPropertyChanged(nameof(CanResetPassword));
        StatusMessage=result.Message;
    }
    [ObservableProperty] private int _selectedStatusIndex;
    [ObservableProperty] private string _statusReason="";
    [ObservableProperty] private string _statusMessage="";
    [ObservableProperty] private bool _isSavingStatus;
    [ObservableProperty] private bool _isResettingPassword;
    public bool CanResetPassword=>!IsResettingPassword&&!IsSavingStatus&&!string.Equals(Username,"admin",StringComparison.OrdinalIgnoreCase)
        &&Customer.Roles.Contains("Registered")&&!Customer.Roles.Contains("Guests")&&!Customer.Roles.Contains("PlatformAdministrators")
        &&Customer.LockoutEnd!=DateTimeOffset.MaxValue;
    public async Task<CustomerPasswordResetResult> ResetPasswordAsync(CustomerPasswordResetAuthorization authorization)
    {
        if(!CanResetPassword)return null;
        var reason=authorization?.Reason?.Trim();
        if(string.IsNullOrWhiteSpace(reason)||reason.Length>2000)
        {StatusMessage="请填写复位原因（1 至 2000 字）。";return null;}
        if(string.IsNullOrWhiteSpace(authorization.AdminPassword))
        {StatusMessage="请输入当前管理员密码。";return null;}
        authorization=authorization with{Reason=reason};
        IsResettingPassword=true;OnPropertyChanged(nameof(CanResetPassword));StatusMessage="";
        try
        {
            var result=await _service.ResetCustomerPasswordAsync(Customer.Id,authorization,_token());
            StatusMessage="密码复位已发起，旧会话已撤销；等待客户设置新密码。";
            return result;
        }
        catch(OperationCanceledException)when(_token().IsCancellationRequested){return null;}
        catch(Exception ex)
        {
            StatusMessage=ex is HttpRequestException or TaskCanceledException
                ?"复位结果尚未确认，请勿连续点击；可一分钟后重新生成复位码，旧码随即失效。":ex.Message;
            return null;
        }
        finally{IsResettingPassword=false;OnPropertyChanged(nameof(CanResetPassword));}
    }
    public string Username=>Customer.Username;
    public string RegisteredAtText=>Customer.RegisteredAtText;
    public string LastActivityAtText=>Customer.LastActivityAtText;
    public string RolesText=>Customer.RolesText;
    public IReadOnlyList<CustomerDetailPill> Details=>Customer.Details;
    public IReadOnlyList<string> StatusOptions{get;}=["启用","停用"];
    public bool CanEditStatus=>!string.Equals(Username,"admin",StringComparison.OrdinalIgnoreCase);
    public bool StatusPickerEnabled=>CanEditStatus&&!IsSavingStatus&&!IsResettingPassword;
    public bool HasStatusChange=>CanEditStatus&&(SelectedStatusIndex is 0 or 1)&&(SelectedStatusIndex==0)!=Customer.Active;
    public bool CanSaveStatus=>HasStatusChange&&!IsSavingStatus&&!IsResettingPassword&&!string.IsNullOrWhiteSpace(StatusReason)&&StatusReason.Trim().Length<=2000;

    public PlatformCustomerRowViewModel(PlatformCustomerSummary customer,ICustomerManagementService service,Func<CancellationToken> token)
    {
        Customer=customer;_service=service;_token=token;_selectedStatusIndex=customer.Active?0:1;
    }
    partial void OnSelectedStatusIndexChanged(int value)
    {
        StatusMessage="";_operationId=Guid.NewGuid();
        if(!HasStatusChange)StatusReason="";
        NotifyStatusEditor();
    }
    partial void OnStatusReasonChanged(string value){_operationId=Guid.NewGuid();NotifyStatusEditor();}
    partial void OnIsSavingStatusChanged(bool value)=>NotifyStatusEditor();
    partial void OnIsResettingPasswordChanged(bool value)=>NotifyStatusEditor();
    private void NotifyStatusEditor()
    {
        OnPropertyChanged(nameof(HasStatusChange));OnPropertyChanged(nameof(StatusPickerEnabled));OnPropertyChanged(nameof(CanSaveStatus));
        OnPropertyChanged(nameof(CanResetPassword));
        SaveStatusCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute=nameof(CanSaveStatus))]
    private async Task SaveStatusAsync()
    {
        if(!CanSaveStatus)return;
        StatusMessage="";IsSavingStatus=true;
        var operationId=_operationId;
        try
        {
            var result=await _service.ChangeCustomerStatusAsync(Customer.Id,new(SelectedStatusIndex==0,StatusReason.Trim(),Customer.Active,operationId),_token());
            Customer=Customer with{Active=result.Active,LockoutEnabled=result.LockoutEnabled,LockoutEnd=result.LockoutEnd,AccessFailedCount=result.AccessFailedCount};
            SelectedStatusIndex=result.Active?0:1;StatusReason="";
            OnPropertyChanged(nameof(Customer));OnPropertyChanged(nameof(Details));
            StatusMessage=result.Message??"客户状态已保存。";
        }
        catch(OperationCanceledException)when(_token().IsCancellationRequested){}
        catch(Exception ex)
        {
            StatusMessage=ex is HttpRequestException or TaskCanceledException
                ?"提交结果尚未确认，请刷新客户状态核实后再操作。":ex.Message;
        }
        finally{IsSavingStatus=false;NotifyStatusEditor();}
    }

    [RelayCommand]
    private void CancelStatusChange()
    {
        if(IsSavingStatus)return;
        SelectedStatusIndex=Customer.Active?0:1;StatusReason="";StatusMessage="";
    }
}
