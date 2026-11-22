namespace eShop.ClientApp.Views;

// Owns only the visible overlay. Detach the cached view on close so reopening retains the conversation.
internal sealed class VoucherCorrectionAiDialog : ContentView
{
    private readonly Grid _surface;
    private readonly Border _panel;
    private readonly Action _closed;
    private CancellationTokenRegistration _registration;
    private bool _isClosed;

    internal VoucherCorrectionAiDialog(Grid surface,View content,Action closed,CancellationToken ct)
    {
        _surface=surface;_closed=closed;ZIndex=30;AutomationId="VoucherCorrectionAiDialog";
        var shade=new BoxView {Color=Color.FromArgb("#77000000")};
        var dismiss=new TapGestureRecognizer();dismiss.Tapped+=(_,_)=>Close();shade.GestureRecognizers.Add(dismiss);
        _panel=new Border {Content=content,Padding=4,Stroke=Colors.Transparent,
            StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle {CornerRadius=14},
            HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center};
        _panel.SetAppThemeColor(VisualElement.BackgroundColorProperty,Colors.White,Color.FromArgb("#1E293B"));
        Content=new Grid {Children={shade,_panel}};surface.Children.Add(this);
        _registration=ct.Register(()=>MainThread.BeginInvokeOnMainThread(Close));
    }

    internal void Close()
    {
        if(_isClosed)return;_isClosed=true;_registration.Dispose();
        _panel.Content=null;_surface.Children.Remove(this);_closed();
    }

    protected override void OnSizeAllocated(double width,double height)
    {
        base.OnSizeAllocated(width,height);
        if(width>32&&height>32){_panel.WidthRequest=Math.Min(820,width-32);_panel.HeightRequest=Math.Min(680,height-32);}
    }
}
