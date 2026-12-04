using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.Community;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Views;

public sealed class MaintenanceView : ContentPageBase
{
    private readonly ShopRegistrationService _service;
    private readonly AdminNavigationHost _host;
    private readonly CustomerContext _customers;
    private readonly VerticalStackLayout _body=new() {Padding=16,Spacing=16};
    private CancellationTokenSource _scope=new();
    private CustomerContext.Scope _account;
    private bool _active;
    public MaintenanceView(ShopRegistrationService service,CustomerContext customers)
    {
        _service=service;_customers=customers;Title="维护";
        Content=new ScrollView {Content=_body};AdminNavigationHost.WrapChild(this,null,true);_host=(AdminNavigationHost)Content;
    }
    protected override async void OnAppearing()
    {
        _active=true;_body.Clear();base.OnAppearing();
        if(_host is {} workspace)await workspace.RefreshPlatformAccessAsync();
        if(!_active)return;
        _scope.Dispose();_scope=new();var ct=_scope.Token;var account=_customers.Current.Scope;
        _account=account;_customers.Changed+=IdentityChanged;
        _body.Clear();
        try
        {
            if(Shell.Current is not AppShell shell)return;
            await shell.RefreshMaintenanceAccessAsync(force:true);ct.ThrowIfCancellationRequested();if(!_customers.IsCurrent(account))return;
            if(_host is {} host){host.RefreshAccess();host.SetPageHeader("维护",shell.IsPlatformAdmin||shell.IsPlatformFinance?"平台维护":"小区维护");}
            if(!shell.CanMaintain){_body.Add(BusinessPageTypography.Body("当前账号没有维护权限。"));return;}
            if(shell.IsPlatformAdmin)
            {
                var opening = new VerticalStackLayout { Spacing = 8 };
                opening.Add(BusinessPageTypography.Section("平台财务期初"));
                var openingStatus = BusinessPageTypography.Body("正在读取期初状态…");
                opening.Add(openingStatus);
                var openFinance = Open("平台财务","PlatformExpenses");
                opening.Add(openFinance);
                _body.Add(opening);
                var report=new PlatformFeeReportView(_service,ct,()=>_active&&_customers.IsCurrent(account));
                _body.Add(report);
                _body.Add(BusinessPageTypography.Section("平台维护工作台"));
                _body.Add(BusinessPageTypography.Body("已核验当前账号的平台管理员权限。"));
                _body.Add(Open("小区财务","CommunityExpenses"));
                _body.Add(Open("平台日志","PlatformLogList"));
                var review=new Button { Text="订单争议复核", FontSize=14, MinimumHeightRequest=44, HorizontalOptions=LayoutOptions.Start };
                review.Clicked+=async(_,_)=>await OpenOrderReviewAsync();
                _body.Add(review);
                _body.Add(Open("小区管理","CommunityCaptainWorkspace?section="+Uri.EscapeDataString("辖区与任命")+"&mode=list"));
                await Task.WhenAll(report.LoadAsync(), LoadOpeningAsync(openingStatus, openFinance, account, ct));
            }
            else
            {
                if (shell.IsPlatformFinance)
                    _body.Add(Open("财务工作台", "PlatformExpenses"));
                if (!shell.IsCommunityCaptain) return;
                _body.Add(Open("小区财务 · 已付支出凭证","CommunityExpenses"));
                var snapshot=await _service.CommunityAsync<CommunitySnapshot>("",ct);
                ct.ThrowIfCancellationRequested();if(!_customers.IsCurrent(account))return;
                _body.Add(BusinessPageTypography.Body("作为平台在本小区的全权代表，办理辖区店铺、客户及其他平台事务。"));
                foreach(var d in snapshot.Districts)
                    _body.Add(BusinessPageTypography.Body($"{d.Name} · 店铺 {d.Shops.Count}/100 · 未结事项 {d.Work.Count(w=>w.State is not ("已办结" or "已撤销"))}\n办公地点：{(string.IsNullOrWhiteSpace(d.Office.Address)?"待完善":d.Office.Address)}"));
                _body.Add(Open("办理今日工作","CommunityCaptainWorkspace"));
                _body.Add(Open("会议与处置","CommunityCaptainWorkspace?section="+Uri.EscapeDataString("会议与处置")));
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        catch(Exception e){if(_customers.IsCurrent(account))_body.Add(BusinessPageTypography.Body(e is ShopOperationsRequestException or InvalidOperationException?e.Message:"维护信息暂不可用，请重新打开。"));}
    }
    private async Task LoadOpeningAsync(Label status, Button open, CustomerContext.Scope account, CancellationToken ct)
    {
        try
        {
            var opening = await _service.ReadPlatformOpeningAsync(ct);
            if (ct.IsCancellationRequested || !_customers.IsCurrent(account)) return;
            status.Text = PlatformOpeningEditor.StatusText(opening, includeSubject: true);
            open.Text = opening.Record switch
            {
                { Confirmed: true } => "查看确认记录与收费对账",
                null => "开始办理平台期初",
                _ => "继续办理平台期初"
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or
            System.Text.Json.JsonException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested && _customers.IsCurrent(account))
                status.Text = "平台财务期初暂时无法读取，可打开平台财务重试。";
        }
    }
    private void IdentityChanged()
    {if(_customers.IsCurrent(_account))return;_scope.Cancel();Dispatcher.Dispatch(()=>{_body.Clear();if(_host is {} host)host.ClearAccess();});}
    protected override void OnDisappearing(){_active=false;_customers.Changed-=IdentityChanged;_scope.Cancel();_body.Clear();base.OnDisappearing();}
    private static Button Open(string text,string route)
    {var b=new Button {Text=text,FontSize=14,MinimumHeightRequest=44,HorizontalOptions=LayoutOptions.Start};b.Clicked+=async(_,_)=>await Shell.Current.GoToAsync(route);return b;}

    private async Task OpenOrderReviewAsync()
    {
        var account=_customers.Current.Scope;
        var code=await DisplayPromptAsync("订单争议复核","输入店铺编号/订单交易编号。");
        if (code is null || !_customers.IsCurrent(account)) return;
        var parts=code.Split('/');
        if (parts.Length==2 && int.TryParse(parts[0],out var shop) && shop>0 && Guid.TryParse(parts[1],out var order))
            await Navigation.PushAsync(new OrderAfterSalePage(_service,shop,order,OrderAfterSaleRole.Reviewer));
        else
            await DisplayAlertAsync("编号有误","请核对店铺编号和交易编号。","知道了");
    }
}
