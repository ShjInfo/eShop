using System.Collections.ObjectModel;
using eShop.ClientApp.Models.Shops;
using eShop.ClientApp.Services;
using eShop.ClientApp.Services.Shops;
using eShop.ClientApp.ViewModels.Base;
using Microsoft.Extensions.Logging;

namespace eShop.ClientApp.ViewModels;

public partial class PlatformLogListViewModel(IPlatformLogService service,INavigationService navigation,ILogger<PlatformLogListViewModel> logger=null):ViewModelBase(navigation),IPagedListViewModel
{
    private const int PageSize=50;
    private CancellationTokenSource _lifetime=new();
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage="";
    [ObservableProperty] private bool _showEmpty;
    [ObservableProperty] private int _page=1;
    [ObservableProperty] private int _totalCount;
    public ObservableCollection<PlatformLogRow> Logs{get;}=new();
    public int PageCount=>Math.Max(1,(TotalCount-1)/PageSize+1);
    public string PageText=>$"共 {TotalCount} 条 · 第 {Page} / {PageCount} 页";
    public bool CanPrevious=>!IsLoading&&Page>1;
    public bool CanNext=>!IsLoading&&Page<PageCount;
    public override async Task InitializeAsync()
    {
        if(_lifetime.IsCancellationRequested){_lifetime.Dispose();_lifetime=new();}
        await LoadAsync(1);
    }
    public void Stop()=>_lifetime.Cancel();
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
        if(IsLoading)return;
        IsLoading=true;ErrorMessage="";ShowEmpty=false;
        var ct=_lifetime.Token;
        try
        {
            var result=await service.GetLogsAsync(page,PageSize,ct);ct.ThrowIfCancellationRequested();
            // A refresh can shrink the available page range; retain a valid current page.
            var lastPage=Math.Max(1,(result.TotalCount-1)/PageSize+1);
            if(result.Page>lastPage)result=await service.GetLogsAsync(lastPage,PageSize,ct);
            ct.ThrowIfCancellationRequested();
            Logs.Clear();foreach(var row in result.Items)Logs.Add(row);
            Page=result.Page;TotalCount=result.TotalCount;ShowEmpty=Logs.Count==0;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        catch(Exception ex){logger?.LogError(ex,"日志列表加载失败");ErrorMessage=ex is HttpRequestException or TaskCanceledException?"日志列表加载失败，请检查网络后点击刷新。":ex.Message;}
        finally{IsLoading=false;}
    }
}
