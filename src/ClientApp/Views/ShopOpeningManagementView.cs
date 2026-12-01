using CommunityToolkit.Maui.Views;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;
using Microsoft.Maui.Controls.Shapes;

namespace eShop.ClientApp.Views;

// An always-available entry to the appropriate workflow, never a reset of existing ledgers.
public sealed class ShopOpeningManagementView(ShopRegistrationService service,IShopService direct)
    :ShopFinancePage(service,direct,HelpKeys.InventoryOpening,"开店与期初管理",paginated:false)
{
    protected override string NavigationSection=>"shop-opening-management";
    protected override bool CompactWorkspace=>true;
    protected override bool StreamlinedQuery=>true;
    protected override bool PinExplicitShop=>true;
    private ShopCapabilitiesDto _state;
    private string _scene;
    private Entry _reason;
    private DatePicker _cutoff;
    private Editor _request;
    private string _reasonText="";
    private DateTime _cutoffDate=DateTime.Today;
    private string _requestText="";
    private VerticalStackLayout _sceneBody;

    protected override void ResetShop()
    {
        _state=null;_scene=null;_reasonText="";_requestText="";_cutoffDate=DateTime.Today;
    }
    protected override async Task LoadPageAsync(int page,CancellationToken ct)
    {
        _state=await Get<ShopCapabilitiesDto>("/capabilities",ct);
        ct.ThrowIfCancellationRequested();
        _scene??=_state.InventoryEnabled?"daily":"initial";
        RenderManagement();
    }
    private async Task OpenAsync(string route)
    {
        var shop=CurrentOperationsShop;
        if(shop is null)return;
        var root=Shell.Current.CurrentItem.CurrentItem.CurrentItem.Route;
        await Shell.Current.GoToAsync($"//Main/{root}/{route}{(route.Contains('?')?'&':'?')}shopId={shop.Id}&direct={shop.Direct.ToString().ToLowerInvariant()}");
    }
    private Button Link(string title,string id,string route)=>StyleAction(Action(title,id,ct=>OpenAsync(route)));
    private static Button StyleAction(Button button,bool primary=false)
    {
        button.FontSize=14;button.Padding=new Thickness(16,10);button.MinimumHeightRequest=44;button.CornerRadius=8;
        button.BorderWidth=primary?0:1;
        button.SetAppThemeColor(Button.BackgroundColorProperty,Color.FromArgb(primary?"#176C59":"#F8FAFC"),Color.FromArgb(primary?"#176C59":"#253346"));
        button.SetAppThemeColor(Button.TextColorProperty,primary?Colors.White:Color.FromArgb("#334155"),Colors.White);
        button.SetAppThemeColor(Button.BorderColorProperty,Color.FromArgb("#DCE5E4"),Color.FromArgb("#475569"));
        return button;
    }
    private static Label Description(string text)
    {
        var label=BusinessPageTypography.Body(text);label.FontSize=13;
        label.SetAppThemeColor(Label.TextColorProperty,Color.FromArgb("#64748B"),Color.FromArgb("#CBD5E1"));return label;
    }
    private static Border Panel(View content,int padding=16)
    {
        var panel=new Border {Content=content,Padding=padding,StrokeThickness=1,StrokeShape=new RoundRectangle {CornerRadius=12}};
        panel.SetAppTheme<Brush>(Border.StrokeProperty,new SolidColorBrush(Color.FromArgb("#DCE5E4")),new SolidColorBrush(Color.FromArgb("#475569")));
        panel.SetAppThemeColor(BackgroundColorProperty,Colors.White,Color.FromArgb("#1E293B"));return panel;
    }
    private void RenderManagement()
    {
        Editor.Children.Clear();Rows.Children.Clear();Detail.Children.Clear();
        Editor.Spacing=16;
        var status=new Grid {ColumnDefinitions=[new(GridLength.Star),new(GridLength.Auto)],ColumnSpacing=12};
        var stateText=new VerticalStackLayout {Spacing=4,Children={
            BusinessPageTypography.Section(_state.InventoryEnabled?"首次期初已完成":"首次开店待完成","OpeningManagementStatus"),
            Description($"{(Role=="Owner"?"店主办理":"只读查看")} · {(_state.WriteMode==2?"维护模式":"请选择本次需要办理的事项")}")}};
        status.Add(stateText);
        var refresh=StyleAction(Action("↻","OpeningManagementRefresh",RefreshAsync));refresh.Padding=0;refresh.WidthRequest=40;
        refresh.VerticalOptions=LayoutOptions.Center;ToolTipProperties.SetText(refresh,"刷新办理状态");SemanticProperties.SetDescription(refresh,"刷新办理状态");status.Add(refresh,1);
        Editor.Children.Add(Panel(status));
        var choices=new OpeningManagementChoices();
        foreach(var (key,title) in new[]{("initial","首次开店"),("daily","日常核对"),("coordinated","重开与交接"),("backup","备份恢复")})
        {
            var selected=_scene==key;
            var button=StyleAction(Action(title,$"OpeningScene{key}",ct=>{_scene=key;RenderManagement();return Task.CompletedTask;}));
            button.HorizontalOptions=LayoutOptions.Fill;button.MinimumHeightRequest=48;button.Padding=new Thickness(8,10);
            if(selected){button.SetAppThemeColor(Button.BackgroundColorProperty,Color.FromArgb("#E8F3EF"),Color.FromArgb("#194D40"));
                button.SetAppThemeColor(Button.TextColorProperty,Color.FromArgb("#14634F"),Colors.White);
                button.SetAppThemeColor(Button.BorderColorProperty,Color.FromArgb("#176C59"),Color.FromArgb("#6FBFA6"));button.BorderWidth=2;}
            SemanticProperties.SetDescription(button,title+(selected?"，已选中":"，点击查看"));
            choices.Children.Add(button);
        }
        _sceneBody=new VerticalStackLayout {Padding=new Thickness(4,8,4,4),Spacing=12};
        var content=new VerticalStackLayout {Spacing=12,Children={choices,new BoxView {HeightRequest=1,Color=Color.FromArgb("#DFE8E5")},_sceneBody}};
        Editor.Children.Add(Panel(content));
        var note=Description("原订单、资金流水、库存台账及期初记录保留。进入或切换场景不会启用、清零或改账。");
        note.FontSize=12;Editor.Children.Add(note);
        if(_scene=="initial")
        {
            _sceneBody.Children.Add(BusinessPageTypography.Section("首次开店"));
            if(_state.InventoryEnabled)
            {
                _sceneBody.Children.Add(Description("首次期初已经完成，本入口只查看历史，不重复建立期初。经营中的差异请选择日常盘点；重开、迁移或交接请选择平台协同场景。"));
                _sceneBody.Children.Add(Link("查看期初记录","OpeningManagementRecords","ShopOpeningRecords"));
            }
            else if(Role=="Owner"&&_state.WriteMode!=2)
            {
                _sceneBody.Children.Add(Description("继续本店七步向导，读取已保存草稿。最后核对、试算、确认启用是独立操作，进入本页不会启用。"));
                _sceneBody.Children.Add(StyleAction(Link("继续开店设置","OpeningManagementContinue","ShopInventoryOpening"),primary:true));
            }
            else _sceneBody.Children.Add(Description("请由本店店主办理；最终维护模式下需先与平台确认恢复办理条件。"));
        }
        else if(_scene=="daily")
        {
            _sceneBody.Children.Add(BusinessPageTypography.Section("日常盘点与纠错"));
            _sceneBody.Children.Add(Description("库存差异使用盘点及调整单；资金差异先核对账户流水，再按原因办理收支或会计调整；欠款核对原订单及核销记录。不新增一份首次期初，不覆盖历史余额。"));
            if(!_state.InventoryEnabled)_sceneBody.Children.Add(Description("本店尚未完成首次期初。历史可核对，日常库存写入仍受启用状态和维护模式限制。"));
            var daily=new OpeningManagementChoices(2);
            foreach(var (title,id,route) in new[]{
                ("库存盘点","OpeningManagementStock","ShopPurchasingWorkspace?section=shop-inventory-reports"),
                ("资金流水","OpeningManagementFunds","ShopFinanceCashflow?section=shop-finance-cashflow"),
                ("往来款项","OpeningManagementPayables","ShopPurchasingWorkspace?section=shop-payables"),
                ("会计凭证","OpeningManagementVouchers","ShopFinanceVouchers?section=shop-finance-vouchers")})
            {var link=Link(title+"  ›",id,route);link.HorizontalOptions=LayoutOptions.Fill;daily.Children.Add(link);}
            _sceneBody.Children.Add(daily);
        }
        else if(_scene=="backup")
        {
            _sceneBody.Children.Add(BusinessPageTypography.Section("备份与数据恢复"));
            _sceneBody.Children.Add(Description("在数据库所在主机定期备份，并选择U盘、NAS、平台云或已有第三方服务保存加密副本。恢复营业库须经平台审核与店主确认；此入口不重置数据。"));
            _sceneBody.Children.Add(Link("设置备份／查看恢复申请","OpeningManagementBackup","ShopBackups"));
        }
        else
        {
            _sceneBody.Children.Add(BusinessPageTypography.Section("重开、迁移与经营交接"));
            _sceneBody.Children.Add(Description("这类事项先与平台协同确定切点和处理方案，不能由店主直接重复初始化。平台同意核查，也不等同于同意清零或已经完成入账。"));
            var process=new VerticalStackLayout {Spacing=10,Padding=new Thickness(0,10)};
            foreach(var step in new[]{
                "1 · 店主申请：说明原因、拟核对日期、涉及库存／资金／往来及未结订单。",
                "2 · 平台核查：确认主体和店主权限、经营状态、未结订单及账期，商定停业窗口和处理方案。",
                "3 · 店主核对：按确定的切点盘点并核对，记录账实差异，保留原台账与单据。",
                "4 · 平台复核：检查差异依据、未结业务处理及资产负债平衡；有疑问退回补充。",
                "5 · 店主确认：仅执行获确认的盘点／调整或独立新账套方案，不重复执行首次期初。",
                "6 · 留档恢复：双方留存核对及处理结果，确认恢复营业；历史期初与本次记录分开。"})
                process.Children.Add(Description(step));
            _sceneBody.Children.Add(new Expander {Header=Description("办理流程与核对要求  ▾"),Content=process,AutomationId="OpeningCoordinationProcess"});
            if(Role=="Owner")
            {
                // Rebuild native controls from form values when changing scenes or returning to this page.
                _reason=new Entry {Text=_reasonText,Placeholder="说明重新核对的原因与涉及范围",MaxLength=500,AutomationId="OpeningCoordinationReason"};
                _cutoff=new DatePicker {Date=_cutoffDate,AutomationId="OpeningCoordinationDate"};
                _request=new Editor {Text=_requestText,IsReadOnly=true,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=140,IsVisible=!string.IsNullOrWhiteSpace(_requestText),FontSize=13,AutomationId="OpeningCoordinationText"};
                _reason.TextChanged+=(_,e)=>{_reasonText=e.NewTextValue??"";_requestText="";_request.Text="";_request.IsVisible=false;};
                _cutoff.DateSelected+=(_,e)=>{_cutoffDate=e.NewDate??DateTime.Today;_requestText="";_request.Text="";_request.IsVisible=false;};
                _sceneBody.Children.Add(BusinessPageTypography.Section("准备平台协同申请"));
                _sceneBody.Children.Add(Field("申请原因及范围",_reason));
                _sceneBody.Children.Add(Field("拟核对日期（待平台确认）",_cutoff));
                _sceneBody.Children.Add(StyleAction(Action("生成申请说明","OpeningCoordinationPrepare",ct=>
                {
                    if(string.IsNullOrWhiteSpace(_reason.Text)){Message("请填写申请原因与涉及范围。");return Task.CompletedTask;}
                    _requestText=$"店铺：{CurrentOperationsShop.Name}（{CurrentOperationsShop.Id}）\n事项：重开／迁移／经营交接核对\n拟核对日期：{_cutoff.Date:yyyy-MM-dd}（待确认）\n原因及范围：{_reason.Text.Trim()}\n当前首次期初：{(_state.InventoryEnabled?"已完成":"未完成")}\n请平台确认业务切点、停业窗口、未结订单与往来处理、差异依据及最终执行方案。原库存、资金、订单和会计记录全部保留；本说明不授权清零或重复入账。";
                    _request.Text=_requestText;_request.IsVisible=true;Message("申请说明已生成，尚未提交到平台，也未改变营业或账务状态。");return Task.CompletedTask;
                }),primary:true));
                _sceneBody.Children.Add(_request);
                var copy=StyleAction(Action("复制说明","OpeningCoordinationCopy",async ct=>
                {
                    if(string.IsNullOrEmpty(_requestText)){Message("请先生成协同申请说明。");return;}
                    await Clipboard.Default.SetTextAsync(_requestText);Message("已复制。请通过平台联系渠道提交并取得明确处理方案；复制不代表已提交或获批。");
                }));
                copy.IsVisible=!string.IsNullOrWhiteSpace(_requestText);
                _request.TextChanged+=(_,_)=>copy.IsVisible=!string.IsNullOrWhiteSpace(_request.Text);
                _sceneBody.Children.Add(copy);
                _sceneBody.Children.Add(Description("上面的说明可供协商切点。需要线上留档时，请进入备份与数据恢复，选择期初差异核对与调整并提交申请；审批不会直接入账或重置账套。"));
                _sceneBody.Children.Add(Link("提交平台核对与调整申请","OpeningCoordinationOnline","ShopBackups"));
            }
        }
    }
}


// Equal-width scene choices stay together with their content, and wrap for narrow screens.
internal sealed class OpeningManagementChoices:Grid
{
    private int _columns;
    private readonly int _maxColumns;
    internal OpeningManagementChoices(int maxColumns=4){_maxColumns=maxColumns;ColumnSpacing=8;RowSpacing=8;}
    protected override void OnSizeAllocated(double width,double height)
    {
        base.OnSizeAllocated(width,height);
        var columns=Math.Min(_maxColumns,width>=620?4:width>=340?2:1);
        if(width<=0||columns==_columns)return;
        _columns=columns;ColumnDefinitions.Clear();RowDefinitions.Clear();
        for(var i=0;i<columns;i++)ColumnDefinitions.Add(new(GridLength.Star));
        for(var i=0;i<Children.Count;i++)
        {
            if(i%columns==0)RowDefinitions.Add(new(GridLength.Auto));
            SetRow((BindableObject)Children[i],i/columns);SetColumn((BindableObject)Children[i],i%columns);
        }
    }
}
