using eShop.Accounts;
using eShop.ClientApp.Services.Identity;

namespace eShop.ClientApp.Views;

public sealed class AccountDevicesView(AccountDevicesService service,CustomerContext customers):ContentPageBase
{
    private readonly VerticalStackLayout _rows=new(){Spacing=12};
    private readonly Label _message=BusinessPageTypography.Body("");
    private CancellationTokenSource _life;
    private CustomerContext.Scope _account;
    private bool _busy;
    private int _generation;
    protected override void OnAppearing()
    {
        Title="登录设备";
        if(Content is null)
        {
            var refresh=new Button {Text="刷新",FontSize=13,MinimumHeightRequest=40,AutomationId="AccountDevicesRefresh"};
            refresh.Clicked+=async(_,_)=>await LoadAsync();
            var back=new Button {Text="返回",FontSize=13,MinimumHeightRequest=40};
            back.Clicked+=async(_,_)=>await Shell.Current.GoToAsync("..");
            var tools=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto)],ColumnSpacing=8};
            tools.Add(BusinessPageTypography.Section("登录设备"));tools.Add(refresh,1);tools.Add(back,2);
            Content=new ScrollView {Content=new VerticalStackLayout {Padding=16,Spacing=14,Children={tools,
                BusinessPageTypography.Body("支持多台设备同时登录。可退出其他登录会话，当前设备继续使用。"),_message,_rows}}};
        }
        _life?.Cancel();_life=new();_generation++;_busy=false;_account=customers.Current.Scope;customers.Changed+=AccountChanged;
        base.OnAppearing();
        if(_account.IsAuthenticated)_=LoadAsync();else{_rows.Clear();_message.Text="请先登录后管理登录设备。";}
    }
    protected override void OnDisappearing()
    {
        customers.Changed-=AccountChanged;_life.Cancel();base.OnDisappearing();
    }
    private void AccountChanged()
    {
        if(customers.IsCurrent(_account))return;
        var generation=_generation;
        _life?.Cancel();Dispatcher.Dispatch(()=>
        {
            if(generation!=_generation||customers.IsCurrent(_account))return;
            _rows.Clear();_message.Text=customers.Current.Scope.IsAuthenticated
                ?"账号已变化，请重新打开登录设备。":"当前登录已失效，请重新登录。";
        });
    }
    private async Task LoadAsync()
    {
        if(_busy||_life.IsCancellationRequested||!customers.IsCurrent(_account))return;
        var life=_life;var account=_account;var generation=_generation;
        _busy=true;_rows.Clear();_message.Text="正在读取登录设备…";
        try
        {
            await service.DescribeCurrentAsync(life.Token);
            var items=await service.ListAsync(life.Token);
            if(life.IsCancellationRequested||generation!=_generation||!customers.IsCurrent(account))return;
            _rows.Clear();foreach(var item in items)_rows.Add(Row(item));
            _message.Text=$"共 {items.Length} 个有效登录会话。设备名称为客户端提供，最近验证时间不代表持续在线。";
        }
        catch(OperationCanceledException)when(life.IsCancellationRequested){}
        catch(Exception error){if(generation==_generation&&customers.IsCurrent(account))_message.Text=error is HttpRequestException?"暂时无法连接，请重试。":error.Message;}
        finally{if(generation==_generation)_busy=false;}
    }
    private View Row(AccountDeviceSession item)
    {
        var life=_life;var account=_account;var generation=_generation;
        var name=BusinessPageTypography.Section(item.DeviceName+(item.IsCurrent?" · 当前设备":""));
        var details=BusinessPageTypography.Body($"系统：{item.Platform}\n登录：{item.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}\n最近验证：{item.LastSeenAt.ToLocalTime():yyyy-MM-dd HH:mm}");details.FontSize=12;
        var body=new VerticalStackLayout {Spacing=8,Children={name,details}};
        if(!item.IsCurrent)
        {
            var exit=new Button {Text="退出此设备",FontSize=13,MinimumHeightRequest=44,HorizontalOptions=LayoutOptions.Start,AutomationId="RevokeDevice_"+item.SessionId};
            exit.Clicked+=async(_,_)=>
            {
                if(_busy||life.IsCancellationRequested||generation!=_generation||!customers.IsCurrent(account))return;
                if(!await DisplayAlertAsync("退出其他设备",$"让“{item.DeviceName}”退出登录？该会话再次访问时需要重新登录，当前设备保留登录。","确认退出","取消"))return;
                if(_busy||life.IsCancellationRequested||generation!=_generation||!customers.IsCurrent(account))return;
                _busy=true;exit.IsEnabled=false;
                try{await service.RevokeAsync(item.SessionId,life.Token);if(generation==_generation&&customers.IsCurrent(account))_message.Text="已退出所选登录会话。";}
                catch(OperationCanceledException)when(life.IsCancellationRequested){}
                catch(Exception error){if(generation==_generation&&customers.IsCurrent(account))_message.Text=error.Message;return;}
                finally{if(generation==_generation)_busy=false;exit.IsEnabled=true;}
                if(life.IsCancellationRequested||generation!=_generation||!customers.IsCurrent(account))return;
                await LoadAsync();
            };
            body.Add(exit);
        }
        var border=new Border {Content=body,Padding=16,StrokeThickness=1,StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle {CornerRadius=10}};
        border.SetAppTheme<Brush>(Border.StrokeProperty,new SolidColorBrush(Color.FromArgb("#DCE5E4")),new SolidColorBrush(Color.FromArgb("#475569")));
        return border;
    }
}
