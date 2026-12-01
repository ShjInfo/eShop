using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
namespace eShop.ClientApp.Views;

public sealed class ShopChatListPage : ContentPage
{
    private readonly ShopChatWorkspace _workspace;

    public ShopChatListPage(ShopRegistrationService service, CustomerContext customers, Guid? thread = null)
    {
        _workspace = new ShopChatWorkspace(service, customers, () => Navigation.PopModalAsync(false), thread);
#if WINDOWS || ANDROID
        Title = "站内私信";
#else
        Title = "实时聊天";
#endif
        Content = _workspace;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _workspace.Start();
    }

    protected override void OnDisappearing()
    {
        _workspace.Stop();
        base.OnDisappearing();
    }
}

internal sealed partial class ShopChatWorkspace : ContentView
{
    private readonly ShopRegistrationService service;
    private readonly CustomerContext customers;
    private readonly CustomerContext.Scope scope;
    private readonly Func<Task> _closeWorkspace;
    private readonly VerticalStackLayout items=new(){Spacing=10};
    private readonly Label status=new(){FontSize=12};
    private CancellationTokenSource lifetime;
    private bool loading;
    private Guid? initialThread;
    public ShopChatWorkspace(ShopRegistrationService service, CustomerContext customers, Func<Task> closeWorkspace = null, Guid? thread = null)
    {
        this.service=service;this.customers=customers;scope=customers.Current.Scope;
        _closeWorkspace = closeWorkspace;
        initialThread = thread;
#if WINDOWS || ANDROID
        Content = CreateWindowsWorkspace();
#else
        var close=new Button{Text="×",WidthRequest=44};close.Clicked+=async(_,_)=>await _closeWorkspace();
        var letters=new Button{Text="信件与通知"};letters.Clicked+=async(_,_)=>{await _closeWorkspace();await Shell.Current.GoToAsync("Notifications");};
        var refresh=new Button{Text="刷新"};refresh.Clicked+=async(_,_)=>await LoadAsync();
        var contacts = new Button {Text = "通讯录"};
        contacts.Clicked += async (_, _) =>
        {
            if (customers.IsCurrent(scope))
                await Navigation.PushModalAsync(new ContactDirectoryPage(service, customers, scope));
        };
        var header=new Grid{ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=8};header.Add(new Label{Text="实时聊天",FontSize=16,VerticalTextAlignment=TextAlignment.Center});header.Add(close,1);
        Content=new ScrollView{Content=new VerticalStackLayout{Padding=16,Spacing=12,MaximumWidthRequest=1000,Children={header,contacts,letters,refresh,status,items}}};
#endif
    }
    internal void Start()
    {
        if (lifetime is { IsCancellationRequested: false }) return;
        lifetime?.Dispose();
        lifetime = new CancellationTokenSource();
        customers.Changed -= AccountChanged;
        customers.Changed += AccountChanged;
#if WINDOWS || ANDROID
        _ = WatchDirectoryAsync(lifetime.Token);
#endif
        _ = StartAsync(lifetime.Token);
    }

    internal void Stop()
    {
        customers.Changed -= AccountChanged;
        lifetime?.Cancel();
#if WINDOWS || ANDROID
        CloseRightPane();
#endif
    }
    private void AccountChanged(){if(!customers.IsCurrent(scope))MainThread.BeginInvokeOnMainThread(()=>{lifetime?.Cancel();items.Clear();status.Text="账号已变更，请重新打开私信。";
#if WINDOWS || ANDROID
        ClearDirectory();
#endif
    });}
    private async Task StartAsync(CancellationToken ct)
    {
        try
        {
            await LoadAsync();
#if WINDOWS || ANDROID
            if (initialThread is { } thread && !ct.IsCancellationRequested && customers.IsCurrent(scope))
            {
                initialThread = null;
                await OpenLettersAsync(thread);
                if (_directoryIsOverlay) SetDirectoryVisible(false);
            }
#endif
            await service.WatchChatsAsync(()=>MainThread.InvokeOnMainThreadAsync(LoadAsync),_=>{},ct);
        }
        catch(OperationCanceledException){}
    }
    private async Task LoadAsync()
    {
        if(loading||lifetime is null||lifetime.IsCancellationRequested)return;loading=true;
        try{
            if(!customers.IsCurrent(scope)){items.Clear();status.Text="账号已变更，请重新打开私信。";return;}
            if(!scope.IsAuthenticated){status.Text="请先登录，再与店主沟通。";return;}
            var token = lifetime.Token;
            var rows=await service.ChatsAsync(token);if(!customers.IsCurrent(scope)||token.IsCancellationRequested)return;
            items.Clear();status.Text=rows.Length==0?"暂无会话。从店铺名片或商品详情发起沟通。":"点击会话开始沟通。";
            foreach(var row in rows){
                var button=new Button{Text=$"{row.ShopName} · {(row.IsCustomer?"店主":row.CustomerName)}{(row.Unread>0?$"　{(row.Unread>99?"...":row.Unread.ToString())}条未读":"")}\n{row.Preview}",HorizontalOptions=LayoutOptions.Fill,FontSize=14,CornerRadius=12,MinimumHeightRequest=80};
                button.Clicked+=async(_,_)=>{if(customers.IsCurrent(scope))await Navigation.PushModalAsync(new ShopChatPage(service,customers,scope,row.Id));};items.Add(button);
            }
        }catch(OperationCanceledException){}catch(Exception e)when(e is HttpRequestException or InvalidOperationException or IOException){status.Text=e.Message;}
        finally{loading=false;}
    }
}
