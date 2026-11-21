#if DEBUG && WINDOWS
namespace eShop.ClientApp.Views.Development;

// UI-only preview: no shop services, authentication, terminals, shifts or payment calls.
internal static class PosFocusPreview
{
    internal static bool Enabled=>(AppContext.TryGetSwitch("eShop.PosFocusPreview",out var enabled)&&enabled)||Environment.GetEnvironmentVariable("ESHOP_POS_FOCUS_PREVIEW")=="1";
    internal static Shell CreateShell()
    {
        var page=new PreviewPage();var other=new ContentPage {Title="其他页面",Content=new Label {Text="导航已恢复。此处仅验证布局，不处理营业数据。",Margin=24}};
        var shell=new Shell {FlyoutBehavior=FlyoutBehavior.Disabled};
        shell.Items.Add(new TabBar {Items={new Tab {Title="收银",Items={new ShellContent {Route="PosFocusPreview",Content=page}}},new Tab {Title="其他页面",Items={new ShellContent {Content=other}}}}});
        Routing.RegisterRoute("PosFocusPreviewHelp",typeof(PreviewHelp));return shell;
    }
    private sealed class PreviewPage:ContentPage
    {
        private readonly PosFocusController _focus;
        internal PreviewPage()
        {
            Title="门店POS布局预览";
            Shell.SetTitleView(this,new Label {Text="山海经信息 · 仅布局预览",FontAttributes=FontAttributes.Bold,VerticalOptions=LayoutOptions.Center,FontSize=18});
            var root=new Grid {RowDefinitions={new(GridLength.Auto),new(GridLength.Star)}};
            var tools=new Grid {Padding=12,ColumnDefinitions={new(GridLength.Star),new(GridLength.Auto)}};
            tools.Add(new Label {Text="门店 POS · 操作区展示",FontSize=18,VerticalOptions=LayoutOptions.Center});
            var body=new Grid {ColumnDefinitions={new(new GridLength(200)),new(GridLength.Star)}};
            body.Add(new Label {Text="经营导航\n\n门店POS\n\n订单\n\n商品",Margin=20,TextColor=Color.FromArgb("#155E63")});
            var quantity=new Entry {Text="2",Keyboard=Keyboard.Numeric,AutomationId="PosPreviewQuantity"};
            var help=new Button {Text="打开操作说明（测试离页恢复）",AutomationId="PosPreviewHelp"};
            help.Clicked+=async(_,_)=>await Shell.Current.GoToAsync("PosFocusPreviewHelp");
            var panel=new VerticalStackLayout {Padding=new Thickness(24,42,24,24),Spacing=18,Children={
                new Label {Text="布局预览 · 未连接营业服务",FontSize=14},new Label {Text="商品扫描与收银操作区",FontSize=24,FontAttributes=FontAttributes.Bold},
                new Entry {Placeholder="模拟商品条码（不提交）"},new Label {Text="模拟商品　￥12.00"},quantity,new Label {Text="数量内容在收起／恢复后保留"},help}};
            var operations=new ContentView {Content=panel};body.Add(operations,1,0);
            root.Add(tools,0,0);root.Add(body,0,1);Content=root;
            _focus=new PosFocusController(this,root,tools,body,operations,()=>"山海经信息");_focus.AttachToHeader();
        }
        protected override bool OnBackButtonPressed()=>_focus.Restore()||base.OnBackButtonPressed();
    }
    public sealed class PreviewHelp:ContentPage
    {
        public PreviewHelp(){Title="POS操作说明（布局预览）";Content=new Label {Text="已离开专注操作页：顶栏和TabBar应恢复。返回后POS也保持展开状态。",Margin=24};}
    }
}
#endif
