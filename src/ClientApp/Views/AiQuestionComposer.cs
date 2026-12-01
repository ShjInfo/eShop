namespace eShop.ClientApp.Views;

// Shared by business guidance dialogs; the request owner controls cancellation and billing notices.
internal sealed class AiQuestionComposer : Border
{
    private readonly Editor _question;
    private readonly string _initialText;
    private readonly ImageButton _action;
    private readonly ActivityIndicator _running;
    private bool _busy;
    private string _actionHint;
    internal event EventHandler SubmitRequested;
    internal event EventHandler StopRequested;

    internal bool IsBusy
    {
        get=>_busy;
        set{_busy=value;_question.IsReadOnly=value;UpdateAction();}
    }
    internal string ActionHint
    {
        get=>_actionHint;
        set{_actionHint=value;UpdateAction();}
    }

    internal AiQuestionComposer(Editor question,string actionId)
    {
        AutomationId=actionId+"Composer";
        _question=question;_initialText=question.Text?.Trim()??"";
        var size=DeviceInfo.Idiom==DeviceIdiom.Desktop?36:44;
        Padding=8;Stroke=Color.FromArgb("#CBD5E1");
        StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle {CornerRadius=12};
        this.SetAppThemeColor(BackgroundColorProperty,Colors.White,Color.FromArgb("#1E293B"));
        question.BackgroundColor=Colors.Transparent;
        question.Focused+=(_,_)=>Stroke=Color.FromArgb("#29978A");
        question.Unfocused+=(_,_)=>Stroke=Color.FromArgb("#CBD5E1");
        question.HandlerChanged+=(_,_)=>
        {
#if WINDOWS
            if(question.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox native)
                native.BorderThickness=new Microsoft.UI.Xaml.Thickness(0);
#elif ANDROID
            if(question.Handler?.PlatformView is Android.Widget.EditText native)native.Background=null;
#endif
        };
        _action=new ImageButton {AutomationId=actionId,WidthRequest=size,HeightRequest=size,
            MinimumWidthRequest=size,MinimumHeightRequest=size,CornerRadius=size/2,Padding=10,
            BackgroundColor=Color.FromArgb("#16685F"),HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center};
        _running=new ActivityIndicator {WidthRequest=size+8,HeightRequest=size+8,Color=Color.FromArgb("#29978A"),InputTransparent=true,IsVisible=false};
        var actions=new Grid {WidthRequest=size+8,HeightRequest=size+8,VerticalOptions=LayoutOptions.End,Children={_action,_running}};
        var layout=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=6};
        layout.Add(question);layout.Add(actions,1,0);Content=layout;
        question.TextChanged+=(_,_)=>UpdateAction();
        _action.Clicked+=(_,_)=>
        {
            if(_busy){_action.IsEnabled=false;StopRequested?.Invoke(this,EventArgs.Empty);return;}
            if(string.IsNullOrWhiteSpace(question.Text)){question.Focus();return;}
            SubmitRequested?.Invoke(this,EventArgs.Empty);
        };
        UpdateAction();
    }

    private void UpdateAction()
    {
        var empty=string.IsNullOrWhiteSpace(_question.Text);
        var initial=!empty&&_question.Text.Trim()==_initialText;
        var glyph=_busy?"\uf04d":empty?"\uf128":initial?"\uf04b":"\uf062";
        _action.Source=new FontImageSource {Glyph=glyph,FontFamily="FontAwesome-Solid",Size=_busy?12:15,Color=Colors.White};
        var hint=_busy?"停止等待本次回答":empty?"请先输入问题或已核实的业务事实":_actionHint??(initial?"运行本店 AI 指导":"发送问题，依据规则分析");
        ToolTipProperties.SetText(_action,hint);SemanticProperties.SetDescription(_action,hint);
        _action.IsEnabled=true;_running.IsRunning=_busy;_running.IsVisible=_busy;
    }
}
