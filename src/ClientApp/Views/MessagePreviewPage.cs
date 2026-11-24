using eShop.ClientApp.Services.Identity;
using eShop.ClientApp.Services.Shops;
using Microsoft.Extensions.DependencyInjection;

namespace eShop.ClientApp.Views;

public sealed class MessagePreviewPage : ContentPage
{
    private static bool _opening;
    internal static async Task ShowAsync()
    {
        var shell=Shell.Current;
        if(_opening||shell.Navigation.ModalStack.OfType<MessagePreviewPage>().Any())return;
        _opening=true;
        try
        {
            var services=shell.Handler.MauiContext.Services;
            var customers=services.GetRequiredService<CustomerContext>();
            await shell.Navigation.PushModalAsync(new MessagePreviewPage(
                new(services.GetRequiredService<IPlatformMessageService>(),customers),customers),false);
        }
        finally{_opening=false;}
    }
    private readonly MessagePreviewReader _reader;
    private readonly CustomerContext _customers;
    private readonly CustomerContext.Scope _customer;
    private readonly CancellationTokenSource _lifetime=new(TimeSpan.FromSeconds(15));
    private readonly VerticalStackLayout _items=new(){Spacing=8};
    private readonly Label _status=new(){Text="正在读取私信…",FontSize=12};
    private readonly Label _unread=new(){FontSize=13};
    private bool _closing;
    public MessagePreviewPage(MessagePreviewReader reader,CustomerContext customers)
    {
        _reader=reader;_customers=customers;_customer=customers.Current.Scope;Title="私信预览";
        var close=new Button {Text="×",FontSize=20,WidthRequest=44,HeightRequest=44,BackgroundColor=Colors.Transparent,TextColor=Colors.Gray};
        close.Clicked+=async(_,_)=>await DismissAsync();SemanticProperties.SetDescription(close,"关闭私信预览");
        var heading=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto),new(GridLength.Auto)]};
        heading.Add(new Label {Text="私信",FontSize=16,VerticalTextAlignment=TextAlignment.Center});heading.Add(close,2,0);
        var more=new Button {Text="…",FontSize=18,HeightRequest=44,WidthRequest=44,Padding=0,BackgroundColor=Colors.Transparent,TextColor=Colors.Gray,AutomationId="MessagePreviewMore"};
        heading.Add(more,1,0);
        SemanticProperties.SetDescription(more,"查看全部私信");ToolTipProperties.SetText(more,"查看全部私信");more.Clicked+=async(_,_)=>await OpenAsync(null);
        var footer=new Grid {ColumnDefinitions=[new(GridLength.Star)],ColumnSpacing=12};footer.Add(_unread);
        var body=new VerticalStackLayout{Spacing=12,Children={heading,new ScrollView{Content=_items,MaximumHeightRequest=310},_status,footer}};
        var panel=new Border {Content=body,Padding=16,Stroke=Color.FromArgb("#DFE7E2"),StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=14},
            HorizontalOptions=LayoutOptions.End,VerticalOptions=LayoutOptions.Start,Margin=new Thickness(16,16),BackgroundColor=Colors.White};
        var backdrop=new BoxView {Color=Color.FromArgb("#55000000")};
        var tap=new TapGestureRecognizer();tap.Tapped+=async(_,_)=>await DismissAsync();backdrop.GestureRecognizers.Add(tap);
        Content=new Grid{Children={backdrop,panel}};BackgroundColor=Colors.Transparent;
        SizeChanged+=(_,_)=>panel.WidthRequest=Math.Max(0,Math.Min(420,Width-32));
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();_customers.Changed+=ContextChanged;
        try
        {
            var snapshot=await _reader.ReadAsync(_lifetime.Token);
            if(!Current()||_closing)return;
            foreach(var row in snapshot.Rows)
            {
                var message=row.Message;
                var body=new VerticalStackLayout{Spacing=4,Children={
                    new Label{Text=(row.IsUnread?"● ":"")+message.FromName+" · "+message.TimeText,FontSize=12,TextColor=row.IsUnread?Color.FromArgb("#176C59"):Colors.Gray,MaxLines=1,LineBreakMode=LineBreakMode.TailTruncation},
                    new Label{Text=message.Subject,FontSize=14,FontAttributes=row.IsUnread?FontAttributes.Bold:FontAttributes.None,MaxLines=1,LineBreakMode=LineBreakMode.TailTruncation},
                    new Label{Text=row.Summary,FontSize=12,TextColor=Colors.Gray,MaxLines=2,LineBreakMode=LineBreakMode.TailTruncation}}};
                var card=new Border{Content=body,Padding=10,Stroke=Color.FromArgb("#DFE7E2"),BackgroundColor=row.IsUnread?Color.FromArgb("#F0F7F3"):Colors.White};
                var open=new TapGestureRecognizer();open.Tapped+=async(_,_)=>await OpenAsync(message.ThreadId);card.GestureRecognizers.Add(open);
                SemanticProperties.SetDescription(card,(row.IsUnread?"未读，":"")+message.Subject+"，查看会话");
                _items.Add(card);
            }
            _status.Text=!snapshot.Customer.IsAuthenticated?"登录后查看私信。":snapshot.Rows.Count==0?"暂无私信。":"预览不会标记已读，点击消息查看会话。";
            _unread.Text=snapshot.Customer.IsAuthenticated?$"未读 {snapshot.Unread} 条":"";
            _customers.TrySetUnreadCount(snapshot.Customer,snapshot.Unread);
        }
        catch(OperationCanceledException){if(Current()&&!_closing)_status.Text="读取超时，请重新打开重试。";}
        catch(Exception){if(Current()&&!_closing)_status.Text="暂时无法读取，点击 … 到私信列表重试。";}
    }
    private bool Current()=>_customers.IsCurrent(_customer);
    private async Task OpenAsync(Guid? thread)
    {
        if(_closing)return;
        if(!Current()){await DismissAsync();return;}
        await DismissAsync();
        if(!Current())return;
        var parameters=new ShellNavigationQueryParameters();
        if(thread.HasValue){parameters["previewThreadId"]=thread.Value;parameters["previewSubject"]=_customer.UserId;}
        await Shell.Current.GoToAsync("Notifications",parameters);
    }
    private void ContextChanged(){if(!Current())Dispatcher.Dispatch(async()=>await DismissAsync());}
    public async Task DismissAsync()
    {
        if(_closing)return;_closing=true;_lifetime.Cancel();
        if(Navigation.ModalStack.LastOrDefault()==this)await Navigation.PopModalAsync(false);
    }
    protected override void OnDisappearing()
    {
        _customers.Changed-=ContextChanged;_lifetime.Cancel();_items.Clear();_unread.Text="";base.OnDisappearing();
    }
}
