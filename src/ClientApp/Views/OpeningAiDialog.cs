namespace eShop.ClientApp.Views;

internal sealed class OpeningAiDialog : ContentView
{
    private readonly Grid _surface;
    private readonly Border _panel;
    private CancellationTokenRegistration _registration;
    private readonly Action _closed;
    private bool _isClosed;
    internal OpeningAiDialog(Grid surface,View content,CancellationToken ct=default,Action closed=null)
    {
        _surface=surface;_closed=closed;ZIndex=20;BackgroundColor=Color.FromArgb("#77000000");
        _panel=new Border {Content=content,BackgroundColor=Colors.White,Padding=8,StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle {CornerRadius=14},HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center};
        Content=new Grid {Children={_panel}};surface.Children.Add(this);
        _registration=ct.Register(()=>MainThread.BeginInvokeOnMainThread(Close));
    }
    internal void Close(){if(_isClosed)return;_isClosed=true;_registration.Dispose();_surface.Children.Remove(this);_closed?.Invoke();}
    protected override void OnSizeAllocated(double width,double height)
    {
        base.OnSizeAllocated(width,height);
        if(width>32&&height>32){_panel.WidthRequest=Math.Min(760,width-32);_panel.HeightRequest=Math.Min(680,height-32);}
    }
}
