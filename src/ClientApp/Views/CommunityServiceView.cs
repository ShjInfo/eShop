using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using eShop.Community;

namespace eShop.ClientApp.Views;

public sealed class CommunityServiceView : ContentPageBase
{
    private readonly ShopRegistrationService _service;
    private readonly CustomerContext _customers;
    private readonly VerticalStackLayout _body=new() {Padding=16,Spacing=16};
    private readonly VerticalStackLayout _items=new() {Spacing=16};
    private readonly Label _message=BusinessPageTypography.Body("");
    private CancellationTokenSource _lifetime=new();
    private CustomerContext.Scope _account;
    private bool _busy;
    public CommunityServiceView(ShopRegistrationService service,CustomerContext customers)
    {
        _service=service;_customers=customers;Title="本小区服务";
        _body.Add(_message);_body.Add(_items);Content=new ScrollView {Content=_body};TaskPageNavigation.Attach(this);
    }
    protected override async void OnAppearing()
    {base.OnAppearing();_lifetime.Dispose();_lifetime=new();_account=_customers.Current.Scope;_customers.Changed+=IdentityChanged;await Run(Load);}
    protected override void OnDisappearing(){_customers.Changed-=IdentityChanged;_lifetime.Cancel();base.OnDisappearing();}
    private void IdentityChanged()
    {if(_customers.IsCurrent(_account))return;_lifetime.Cancel();Dispatcher.Dispatch(()=>{_items.Clear();_message.Text="账号或后端已切换，请重新打开小区服务。";});}
    private async Task Run(Func<CancellationToken,Task> action)
    {
        if(_busy||_lifetime.IsCancellationRequested)return;_busy=true;_message.Text="";
        try{if(_customers.IsCurrent(_account))await action(_lifetime.Token);}
        catch(OperationCanceledException)when(_lifetime.IsCancellationRequested){}
        catch(Exception e){if(_customers.IsCurrent(_account))_message.Text=e is ShopOperationsRequestException or InvalidOperationException?e.Message:"服务暂不可用，请稍后重试。";}
        finally{_busy=false;}
    }
    private Button Action(string title,Func<CancellationToken,Task> action)
    {var b=new Button {Text=title,FontSize=14,MinimumHeightRequest=44,HorizontalOptions=LayoutOptions.Start};b.Clicked+=async(_,_)=>await Run(action);return b;}
    private async Task Send(Guid district,CommunityCommand command,CancellationToken ct)
    {await _service.CommunityAsync<CommunityDistrict>($"/service/{district}",ct,command);await Load(ct);_message.Text="已保存。";}
    private async Task Load(CancellationToken ct)
    {
        var result=await _service.CommunityAsync<CommunityServiceSnapshot>("/service",ct);
        ct.ThrowIfCancellationRequested();if(!_customers.IsCurrent(_account))return;
        _items.Clear();_items.Add(Action("刷新",Load));
        if(result.Districts.Length==0)_items.Add(BusinessPageTypography.Body("尚未确认所属小区，请联系平台或本小区团长核实服务关系。"));
        foreach(var d in result.Districts)
        {
            _items.Add(BusinessPageTypography.Section(d.Name+" · "+(string.IsNullOrWhiteSpace(d.CaptainName)?"暂未指定团长":d.CaptainName)));
            _items.Add(BusinessPageTypography.Body(string.IsNullOrWhiteSpace(d.Office.Address)?"办公地点尚未维护。":$"办公地点：{d.Office.Address}\n服务时间：{d.Office.Hours}\n联系方式：{d.Office.Contact}"));
            if(!string.IsNullOrWhiteSpace(d.Office.Address))_items.Add(Action("导航到团长办公地点",async _=>
            {
                var options=new Microsoft.Maui.ApplicationModel.MapLaunchOptions {Name=d.Name+"团长办公室"};
                if(d.Office.Latitude.HasValue&&d.Office.Longitude.HasValue)
                    await Microsoft.Maui.ApplicationModel.Map.Default.OpenAsync(new Microsoft.Maui.Devices.Sensors.Location(d.Office.Latitude.Value,d.Office.Longitude.Value),options);
                else await Microsoft.Maui.ApplicationModel.Map.Default.OpenAsync(new Microsoft.Maui.Devices.Sensors.Placemark {Thoroughfare=d.Office.Address},options);
            }));
            var kind=new Picker {Title="服务类型",FontSize=14};foreach(var k in new[]{"咨询","需求","投诉","申诉"})kind.Items.Add(k);kind.SelectedIndex=0;
            var title=new Entry {Placeholder="事项名称",MaxLength=200,FontSize=14};
            var detail=new Editor {Placeholder="具体情况；申诉请写明决定编号及理由",MaxLength=4000,MinimumHeightRequest=90,FontSize=14};
            _items.Add(kind);_items.Add(title);_items.Add(detail);
            _items.Add(Action("提交给本小区团长",token=>Send(d.Id,new() {Action="service-work",Kind=kind.Items[kind.SelectedIndex],Name=title.Text??"",Text=detail.Text??""},token)));
            _items.Add(BusinessPageTypography.Section("我的服务事项"));
            foreach(var work in d.Work)_items.Add(BusinessPageTypography.Body($"{work.Kind} · {work.Title} · {work.State}"));
            _items.Add(BusinessPageTypography.Section("小区通知与活动"));
            foreach(var n in d.Notices)
            {
                _items.Add(BusinessPageTypography.Body($"{n.Kind} · {n.Title}\n{n.Text}"));
                if(!n.Read)_items.Add(Action("标为已读",token=>Send(d.Id,new() {Action="read-notice",ItemId=n.Id},token)));
                if(n.Kind=="活动")_items.Add(Action(n.Joined?"取消报名":"自愿报名参加",token=>Send(d.Id,new() {Action=n.Joined?"leave":"join",ItemId=n.Id},token)));
            }
        }
    }
}
