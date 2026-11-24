using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

// Moves the existing operation view; collapsing never rebuilds the form or changes a sale.
internal sealed class PosFocusController
{
    private readonly ContentPage _page;
    private readonly Grid _root,_body;
    private readonly View _toolbar,_operations;
    private readonly Func<string> _identity;
    private readonly Grid _focused=new();
    private readonly Button _restore;
    private bool _navVisible,_tabsVisible,_toolbarVisible,_bodyVisible;
    private int _row,_column,_rowSpan,_columnSpan;
    internal bool IsCollapsed {get;private set;}
    internal event Action<bool> StateChanged;
    internal Button CollapseButton {get;}

    internal PosFocusController(ContentPage page,Grid root,View toolbar,Grid body,View operations,Func<string> identity)
    {
        _page=page;_root=root;_toolbar=toolbar;_body=body;_operations=operations;_identity=identity;
        CollapseButton=new Button {Text="▲",AutomationId="PosChromeCollapse",FontSize=12,Padding=0,MinimumHeightRequest=0,
            HeightRequest=18,WidthRequest=72,BackgroundColor=Colors.Transparent,BorderWidth=0,CornerRadius=0};
        CollapseButton.SetAppThemeColor(Button.TextColorProperty,Color.FromArgb("#155E63"),Colors.White);
        SemanticProperties.SetDescription(CollapseButton,"收起顶栏和导航");
        ToolTipProperties.SetText(CollapseButton,"收起顶栏、TabBar和侧栏");
#if WINDOWS || MACCATALYST
        CollapseButton.Opacity=0;
        var pointer=new PointerGestureRecognizer();
        pointer.PointerEntered+=(_,_)=>CollapseButton.Opacity=1;
        pointer.PointerExited+=(_,_)=>{if(!CollapseButton.IsFocused)CollapseButton.Opacity=0;};
        CollapseButton.GestureRecognizers.Add(pointer);
        CollapseButton.Focused+=(_,_)=>CollapseButton.Opacity=1;
        CollapseButton.Unfocused+=(_,_)=>CollapseButton.Opacity=0;
#endif
        CollapseButton.Clicked+=(_,_)=>Collapse();
        _restore=new Button {AutomationId="PosChromeRestore",FontSize=10,Padding=new Thickness(10,0),MinimumHeightRequest=0,HeightRequest=22,
            BackgroundColor=Colors.Transparent,BorderWidth=0,CornerRadius=0};
        _restore.SetAppThemeColor(Button.TextColorProperty,Color.FromArgb("#155E63"),Colors.White);
        ToolTipProperties.SetText(_restore,"恢复顶栏、TabBar和侧栏");
        _restore.Clicked+=(_,_)=>Restore();
        var tongue=new Border {Content=_restore,HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Start,
            MinimumWidthRequest=96,MaximumWidthRequest=220,Opacity=.94,StrokeThickness=1,Stroke=Color.FromArgb("#86B7AF"),
            StrokeShape=new RoundRectangle {CornerRadius=new CornerRadius(0,0,12,12)},ZIndex=20};
        tongue.SetAppThemeColor(VisualElement.BackgroundColorProperty,Color.FromArgb("#ECF7F3"),Color.FromArgb("#163A38"));
        _focused.SetAppThemeColor(VisualElement.BackgroundColorProperty,Colors.White,Color.FromArgb("#182128"));
        _focused.Children.Add(tongue);
        _page.Disappearing+=(_,_)=>Restore();
    }
    internal void AttachToHeader()
    {
        PageContextHeader.SetCustom(_page);
        // Overlay the central handle without increasing Shell's fixed header height.
        var header=Shell.GetTitleView(_page);
        var wrapper=new Grid {HorizontalOptions=LayoutOptions.Fill};
        Shell.SetTitleView(_page,null);
        if(header is not null)wrapper.Add(header);
        CollapseButton.HorizontalOptions=LayoutOptions.Center;
        CollapseButton.VerticalOptions=LayoutOptions.Start;
        CollapseButton.ZIndex=20;
        wrapper.Add(CollapseButton);
        Shell.SetTitleView(_page,wrapper);
        // Windows Shell measures TitleView to its content unless a width is supplied.
        void FitHeader()=>wrapper.WidthRequest=Math.Max(0,_page.Width-32);
        _page.SizeChanged+=(_,_)=>FitHeader();
        _page.Appearing+=(_,_)=>FitHeader();
        if(_page.Width>0)FitHeader();
    }
    internal void RefreshIdentity()
    {
        var name=_identity();_restore.Text=string.IsNullOrWhiteSpace(name)?"街商汇":name;
        SemanticProperties.SetDescription(_restore,_restore.Text+"，点击恢复顶栏和导航");
    }
    internal void Collapse()
    {
        if(IsCollapsed)return;
        PageContextHeader.SetCollapsed(_page,true);
        RefreshIdentity();
        _navVisible=Shell.GetNavBarIsVisible(_page);_tabsVisible=Shell.GetTabBarIsVisible(_page);
        _toolbarVisible=_toolbar.IsVisible;_bodyVisible=_body.IsVisible;
        _row=Grid.GetRow(_operations);_column=Grid.GetColumn(_operations);
        _rowSpan=Grid.GetRowSpan(_operations);_columnSpan=Grid.GetColumnSpan(_operations);
        _body.Children.Remove(_operations);
        Grid.SetRow(_operations,0);Grid.SetColumn(_operations,0);Grid.SetRowSpan(_operations,1);Grid.SetColumnSpan(_operations,1);
        _focused.Children.Insert(0,_operations);
        _toolbar.IsVisible=false;_body.IsVisible=false;
        Grid.SetRow(_focused,0);Grid.SetRowSpan(_focused,_root.RowDefinitions.Count);_focused.ZIndex=10;
        _root.Children.Add(_focused);
        Shell.SetNavBarIsVisible(_page,false);Shell.SetTabBarIsVisible(_page,false);
        IsCollapsed=true;
        StateChanged?.Invoke(true);
    }
    internal bool Restore()
    {
        if(!IsCollapsed)return false;
#if WINDOWS || MACCATALYST
        CollapseButton.Opacity=0;
#endif
        _focused.Children.Remove(_operations);_root.Children.Remove(_focused);
        Grid.SetRow(_operations,_row);Grid.SetColumn(_operations,_column);
        Grid.SetRowSpan(_operations,_rowSpan);Grid.SetColumnSpan(_operations,_columnSpan);
        _body.Children.Add(_operations);
        _toolbar.IsVisible=_toolbarVisible;_body.IsVisible=_bodyVisible;
        Shell.SetNavBarIsVisible(_page,_navVisible);Shell.SetTabBarIsVisible(_page,_tabsVisible);
        IsCollapsed=false;PageContextHeader.SetCollapsed(_page,false);StateChanged?.Invoke(false);return true;
    }
}
