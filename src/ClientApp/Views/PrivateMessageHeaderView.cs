using eShop.Messages;

namespace eShop.ClientApp.Views;

// The active page's header reuses this block; unread state belongs to CustomerContext.
public sealed class PrivateMessageHeaderView : BadgeView
{
    public static readonly BindableProperty UnreadCountProperty=BindableProperty.Create(nameof(UnreadCount),typeof(int),typeof(PrivateMessageHeaderView),0,
        propertyChanged:(view,_,_)=>((PrivateMessageHeaderView)view).RefreshBadge());
    private readonly ImageButton _button;
    public int UnreadCount { get=>(int)GetValue(UnreadCountProperty);set=>SetValue(UnreadCountProperty,value); }
    public event EventHandler Clicked;
    public PrivateMessageHeaderView()
    {
        WidthRequest=40;HeightRequest=40;VerticalOptions=LayoutOptions.Center;
        BadgeColor=Color.FromArgb("#155E63");TextColor=Colors.White;FontSize=10;
        _button=new ImageButton {BackgroundColor=Colors.Transparent,Padding=8,WidthRequest=40,HeightRequest=40,Aspect=Aspect.AspectFit};
        _button.SetDynamicResource(ImageButton.SourceProperty,"PrivateMessageIconForTitleImageSource");
        _button.Clicked+=(_,_)=>{if(IsEnabled)Clicked?.Invoke(this,EventArgs.Empty);};
        Content=_button;RefreshBadge();
        Loaded+=(_,_)=>Handler?.MauiContext?.Services.GetService<Services.Shops.ChatRealtime>()?.Observe();
    }
    private void RefreshBadge()
    {
        Text=MessageBadgeDisplay.Text(UnreadCount);IsBadgeVisible=UnreadCount>0;
        if(_button is null)return;
        var label=UnreadCount>0?$"私信，{UnreadCount}条未读":"私信";
        SemanticProperties.SetDescription(_button,label);ToolTipProperties.SetText(_button,label);
    }
}
