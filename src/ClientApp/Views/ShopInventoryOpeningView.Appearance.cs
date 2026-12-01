using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView
{
    private new static Label Text(string text,string id=null)
    {
        var label=new Label {Text=text,AutomationId=id,FontSize=13,LineHeight=1.35,HorizontalTextAlignment=TextAlignment.Start,
            VerticalTextAlignment=TextAlignment.Center,LineBreakMode=LineBreakMode.WordWrap};
        label.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb("#475569"),Color.FromArgb("#CBD5E1"));
        return label;
    }
    private new static Label Heading(string text)
    {
        var label=Text(text);label.FontSize=14;label.FontAttributes=FontAttributes.Bold;
        label.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb("#172B3A"),Color.FromArgb("#F1F5F9"));
        return label;
    }
    private static Label OpeningCaption(string text,string id=null)
    {
        var label=Text(text,id);label.FontSize=12;
        label.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb("#64748B"),Color.FromArgb("#94A3B8"));
        return label;
    }
    private static Border OpeningPanel(View content,string background="#FFFFFF",string stroke="#E2E8F0")
    {
        var panel=new Border {Content=content,Padding=18,Margin=new Thickness(0,4),StrokeThickness=1,
            StrokeShape=new RoundRectangle {CornerRadius=12}};
        panel.SetAppThemeColor(BackgroundColorProperty,Color.FromArgb(background),Color.FromArgb("#17212E"));
        panel.SetAppTheme<Brush>(Border.StrokeProperty,new SolidColorBrush(Color.FromArgb(stroke)),new SolidColorBrush(Color.FromArgb("#334155")));
        return panel;
    }
    private static Border OpeningStatus(string text,string color,string background,string id=null)
    {
        var label=Text(text,id);label.FontSize=12;
        label.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb(color),Color.FromArgb("#E2E8F0"));
        var badge=new Border {Content=label,Padding=new Thickness(10,5),Margin=new Thickness(0,0,8,4),StrokeThickness=0,
            StrokeShape=new RoundRectangle {CornerRadius=8}};
        badge.SetAppThemeColor(BackgroundColorProperty,Color.FromArgb(background),Color.FromArgb("#253141"));
        return badge;
    }
    private new VerticalStackLayout Field(string label,View input)
    {
        SemanticProperties.SetDescription(input,label);
        var caption=Text(label);caption.FontSize=13;
        var header=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=8};
        header.Add(caption);
        var ai=Action("AI",$"OpeningAiField{AiFieldKey(label)}",ct=>ShowOpeningAiAsync(AiFieldKey(label),label,input,ct));
        ai.Padding=new Thickness(9,2);ai.MinimumHeightRequest=28;ai.FontSize=12;ai.Margin=0;
        ToolTipProperties.SetText(ai,"依据平台规则指导填写，不自动修改");header.Add(ai,1,0);
        return new VerticalStackLayout {Spacing=6,Children={header,input}};
    }
    private new Button Action(string text,string id,Func<CancellationToken,Task> work)
    {
        var button=base.Action(text,id,work);
        var primary=id.StartsWith("OpeningNext",StringComparison.Ordinal)||id is "OpeningApply" or "OpeningPreview";
        button.FontSize=13;button.FontAttributes=primary?FontAttributes.Bold:FontAttributes.None;button.CornerRadius=8;
        button.Padding=new Thickness(16,10);button.MinimumHeightRequest=42;button.Margin=new Thickness(0,4);
        button.BorderWidth=primary?0:1;
        button.BorderColor=Color.FromArgb("#CBD5E1");
        if(primary){button.BackgroundColor=Color.FromArgb("#167451");button.TextColor=Colors.White;}
        else
        {
            button.SetAppThemeColor(Button.BackgroundColorProperty,Colors.White,Color.FromArgb("#1E293B"));
            button.SetAppThemeColor(Button.TextColorProperty,Color.FromArgb("#334155"),Color.FromArgb("#E2E8F0"));
        }
        return button;
    }

    private Button OpeningTool(string text,string id,string hint,Func<CancellationToken,Task> work,double width=88)
    {
        var button=Action(text,id,work);
        button.WidthRequest=button.MinimumWidthRequest=width;
        button.HeightRequest=button.MinimumHeightRequest=DeviceInfo.Idiom==DeviceIdiom.Phone?44:36;
        button.Margin=0;button.Padding=new Thickness(8,0);button.FontSize=12;
        ToolTipProperties.SetText(button,hint);SemanticProperties.SetDescription(button,hint);
        return button;
    }

    private static Grid OpeningHeader(View title,View tools)
    {
        var header=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],
            RowDefinitions=[new(GridLength.Auto),new(GridLength.Auto)],ColumnSpacing=12,RowSpacing=8};
        title.VerticalOptions=LayoutOptions.Center;header.Add(title);header.Add(tools,1,0);
        header.SizeChanged+=(_,_)=>
        {
            var narrow=header.Width>0&&header.Width<430;
            Grid.SetRow(tools,narrow?1:0);Grid.SetColumn(tools,narrow?0:1);Grid.SetColumnSpan(tools,narrow?2:1);
            tools.HorizontalOptions=narrow?LayoutOptions.Start:LayoutOptions.End;
        };
        return header;
    }

    private Border OpeningStepCard(int index,string title,string description,bool complete,VerticalStackLayout body,string statusOverride=null)
    {
        var active=_step==index;
        var dark=Application.Current?.RequestedTheme==AppTheme.Dark;
        var accent=Color.FromArgb(active?"#2563EB":complete?"#15803D":"#64748B");
        var tint=Color.FromArgb(dark?(active?"#172D4D":complete?"#17372C":"#253141")
            :(active?"#EFF6FF":complete?"#F0FDF4":"#F8FAFC"));
        var status=statusOverride??(active?"正在做":complete?"已完成":"还没做");
        var head=new Grid {MinimumHeightRequest=70};
        var toggle=Action("",$"OpeningStep{index}",token=>
        {CaptureDraft();if(_step==0)_dateConfirmed=true;_step=_step==index?-1:index;RenderWizard();return Task.CompletedTask;});
        toggle.BackgroundColor=Colors.Transparent;toggle.BorderWidth=0;toggle.BorderColor=Colors.Transparent;
        toggle.Margin=0;toggle.Padding=0;toggle.HorizontalOptions=LayoutOptions.Fill;toggle.VerticalOptions=LayoutOptions.Fill;
        SemanticProperties.SetDescription(toggle,$"第{index+1}步，{title}，{status}");
        SemanticProperties.SetHint(toggle,active?"点击收起本步骤":"点击展开本步骤");
        ToolTipProperties.SetText(toggle,active?"收起本步骤":"展开本步骤");
        head.Children.Add(toggle);
        var row=new Grid {Padding=new Thickness(16,12),ColumnSpacing=12,ColumnDefinitions={
            new ColumnDefinition(34),new ColumnDefinition(GridLength.Star),new ColumnDefinition(GridLength.Auto),new ColumnDefinition(16)},InputTransparent=true};
        var number=Text(complete&&!active?"✓":(index+1).ToString());number.TextColor=accent;number.FontAttributes=FontAttributes.Bold;
        number.HorizontalTextAlignment=TextAlignment.Center;number.FontSize=15;
        row.Add(new Border {WidthRequest=32,HeightRequest=32,Stroke=accent,StrokeThickness=1,
            BackgroundColor=tint,StrokeShape=new RoundRectangle {CornerRadius=16},Content=number,VerticalOptions=LayoutOptions.Center},0,0);
        var name=Heading(title);name.FontSize=14;name.FontAttributes=active?FontAttributes.Bold:FontAttributes.None;
        var hint=Text(description);hint.FontSize=12;
        row.Add(new VerticalStackLayout {Spacing=3,VerticalOptions=LayoutOptions.Center,Children={name,hint}},1,0);
        var state=Text(status);state.TextColor=accent;state.FontSize=11;
        row.Add(new Border {Padding=new Thickness(10,4),StrokeThickness=0,BackgroundColor=tint,
            StrokeShape=new RoundRectangle {CornerRadius=10},Content=state,VerticalOptions=LayoutOptions.Center},2,0);
        var arrow=Text(active?"⌃":"⌄");arrow.FontSize=18;arrow.TextColor=accent;
        row.Add(arrow,3,0);head.Children.Add(row);
        var section=new VerticalStackLayout {Spacing=0,Children={head}};
        if(active)
        {
            section.Children.Add(new BoxView {HeightRequest=1,Color=dark?Color.FromArgb("#334155"):Color.FromArgb("#E2E8F0")});
            body.Padding=new Thickness(20,16,20,20);body.Spacing=14;section.Children.Add(body);
            PolishOpeningInputs(body);
        }
        var card=new Border {AutomationId=$"OpeningStepCard{index}",Padding=0,Margin=new Thickness(0,5),
            Stroke=active?accent:dark?Color.FromArgb("#475569"):Color.FromArgb(complete?"#BBDFC9":"#DCE3EB"),
            StrokeThickness=active?1.5:1,StrokeShape=new RoundRectangle {CornerRadius=10},Content=section};
        // Keep the completed/current/pending backgrounds visible even when a step is collapsed.
        head.BackgroundColor=tint;
        card.SetAppThemeColor(BackgroundColorProperty,Colors.White,Color.FromArgb("#17212E"));
        return card;
    }
    private static void PolishOpeningInputs(View view)
    {
        if(view is Label label&&label.AutomationId is "OpeningPageCostTotal" or "OpeningBottomCostTotal")
            label.FontAttributes=FontAttributes.None;
        else if(view is CheckBox check)
        {check.WidthRequest=40;check.MinimumWidthRequest=40;check.HeightRequest=40;check.MinimumHeightRequest=40;check.Margin=0;check.VerticalOptions=LayoutOptions.Center;}
        else if(view is Entry entry){entry.HorizontalTextAlignment=TextAlignment.Start;entry.MinimumHeightRequest=40;entry.FontSize=14;}
        else if(view is Picker picker){picker.MinimumHeightRequest=40;picker.FontSize=14;}
        else if(view is DatePicker date){date.MinimumHeightRequest=40;date.FontSize=14;}
        else if(view is Layout layout)foreach(var child in layout.Children.OfType<View>())PolishOpeningInputs(child);
        else if(view is Border {Content:{} content} border)
        {
            border.SetAppTheme<Brush>(Border.StrokeProperty,new SolidColorBrush(Color.FromArgb("#E2E8F0")),new SolidColorBrush(Color.FromArgb("#334155")));
            border.StrokeShape=new RoundRectangle {CornerRadius=8};
            PolishOpeningInputs(content);
        }
    }
}
