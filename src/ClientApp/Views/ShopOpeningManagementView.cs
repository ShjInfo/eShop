using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

// An always-available entry to the appropriate workflow, never a reset of existing ledgers.
public sealed class ShopOpeningManagementView(ShopRegistrationService service,IShopService direct)
    :ShopFinancePage(service,direct,HelpKeys.InventoryOpening,"开店与期初管理",paginated:false)
{
    protected override string NavigationSection=>"shop-opening-management";
    protected override bool CompactWorkspace=>true;
    protected override bool PinExplicitShop=>true;
    private ShopCapabilitiesDto _state;
    private string _scene;
    private Entry _reason;
    private DatePicker _cutoff;
    private Editor _request;
    private string _reasonText="";
    private DateTime _cutoffDate=DateTime.Today;
    private string _requestText="";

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
    private Button Link(string title,string id,string route)=>Action(title,id,ct=>OpenAsync(route));
    private void RenderManagement()
    {
        Editor.Children.Clear();Rows.Children.Clear();Detail.Children.Clear();
        Editor.Children.Add(Heading("选择本次办理场景"));
        Editor.Children.Add(Text($"{CurrentOperationsShop.Name} · {(_state.InventoryEnabled?"已完成首次期初":"首次开店尚未完成")} · {(Role=="Owner"?"店主":"只读查看")}"));
        Editor.Children.Add(Text("首次开店、日常纠错和重新建账使用不同流程。原有订单、资金流水、库存台账及期初记录始终保留，不通过重复初始化清零。"));
        var choices=new FlexLayout {Wrap=Microsoft.Maui.Layouts.FlexWrap.Wrap};
        foreach(var (key,title) in new[]{("initial","首次开店"),("daily","日常盘点与纠错"),("coordinated","重开／迁移／经营交接"),("backup","备份与数据恢复")})
        {
            var button=Action(title,$"OpeningScene{key}",ct=>{_scene=key;RenderManagement();return Task.CompletedTask;});
            button.Margin=new Thickness(0,0,8,8);
            if(_scene==key){button.BackgroundColor=Color.FromArgb("#155E63");button.TextColor=Colors.White;}
            choices.Children.Add(button);
        }
        Editor.Children.Add(choices);
        if(_scene=="initial")
        {
            Editor.Children.Add(Heading("首次开店"));
            if(_state.InventoryEnabled)
            {
                Editor.Children.Add(Text("首次期初已经完成，本入口只查看历史，不重复建立期初。经营中的差异请选择日常盘点；重开、迁移或交接请选择平台协同场景。"));
                Editor.Children.Add(Link("查看期初记录","OpeningManagementRecords","ShopOpeningRecords"));
            }
            else if(Role=="Owner"&&_state.WriteMode!=2)
            {
                Editor.Children.Add(Text("继续本店七步向导，读取已保存草稿。最后核对、试算、确认启用是独立操作，进入本页不会启用。"));
                Editor.Children.Add(Link("继续开店设置","OpeningManagementContinue","ShopInventoryOpening"));
            }
            else Editor.Children.Add(Text("请由本店店主办理；最终维护模式下需先与平台确认恢复办理条件。"));
        }
        else if(_scene=="daily")
        {
            Editor.Children.Add(Heading("日常盘点与纠错"));
            Editor.Children.Add(Text("库存差异使用盘点及调整单；资金差异先核对账户流水，再按原因办理收支或会计调整；欠款核对原订单及核销记录。不新增一份首次期初，不覆盖历史余额。"));
            if(!_state.InventoryEnabled)Editor.Children.Add(Text("本店尚未完成首次期初。历史可核对，日常库存写入仍受启用状态和维护模式限制。"));
            Editor.Children.Add(Link("进销存与库存盘点","OpeningManagementStock","ShopPurchasingWorkspace?section=shop-inventory-reports"));
            Editor.Children.Add(Link("资金账户与流水核对","OpeningManagementFunds","ShopFinanceCashflow?section=shop-finance-cashflow"));
            Editor.Children.Add(Link("供应商往来核对","OpeningManagementPayables","ShopPurchasingWorkspace?section=shop-payables"));
            Editor.Children.Add(Link("财务凭证与调整","OpeningManagementVouchers","ShopFinanceVouchers?section=shop-finance-vouchers"));
        }
        else if(_scene=="backup")
        {
            Editor.Children.Add(Heading("备份与数据恢复"));
            Editor.Children.Add(Text("在数据库所在主机定期备份，并选择U盘、NAS、平台云或已有第三方服务保存加密副本。恢复营业库须经平台审核与店主确认；此入口不重置数据。"));
            Editor.Children.Add(Link("设置备份／查看恢复申请","OpeningManagementBackup","ShopBackups"));
        }
        else
        {
            Editor.Children.Add(Heading("重开、迁移与经营交接"));
            Editor.Children.Add(Text("这类事项先与平台协同确定切点和处理方案，不能由店主直接重复初始化。平台同意核查，也不等同于同意清零或已经完成入账。"));
            foreach(var step in new[]{
                "1 · 店主申请：说明原因、拟核对日期、涉及库存／资金／往来及未结订单。",
                "2 · 平台核查：确认主体和店主权限、经营状态、未结订单及账期，商定停业窗口和处理方案。",
                "3 · 店主核对：按确定的切点盘点并核对，记录账实差异，保留原台账与单据。",
                "4 · 平台复核：检查差异依据、未结业务处理及资产负债平衡；有疑问退回补充。",
                "5 · 店主确认：仅执行获确认的盘点／调整或独立新账套方案，不重复执行首次期初。",
                "6 · 留档恢复：双方留存核对及处理结果，确认恢复营业；历史期初与本次记录分开。"})
                Editor.Children.Add(Text(step));
            if(Role=="Owner")
            {
                // Rebuild native controls from form values when changing scenes or returning to this page.
                _reason=new Entry {Text=_reasonText,Placeholder="说明重新核对的原因与涉及范围",MaxLength=500,AutomationId="OpeningCoordinationReason"};
                _cutoff=new DatePicker {Date=_cutoffDate,AutomationId="OpeningCoordinationDate"};
                _request=new Editor {Text=_requestText,IsReadOnly=true,AutoSize=EditorAutoSizeOption.TextChanges,MinimumHeightRequest=180,AutomationId="OpeningCoordinationText"};
                _reason.TextChanged+=(_,e)=>{_reasonText=e.NewTextValue??"";_requestText="";_request.Text="";};
                _cutoff.DateSelected+=(_,e)=>{_cutoffDate=e.NewDate??DateTime.Today;_requestText="";_request.Text="";};
                Editor.Children.Add(Heading("准备平台协同申请"));
                Editor.Children.Add(Field("申请原因及范围",_reason));
                Editor.Children.Add(Field("拟核对日期（待平台确认）",_cutoff));
                Editor.Children.Add(Action("生成协同申请说明","OpeningCoordinationPrepare",ct=>
                {
                    if(string.IsNullOrWhiteSpace(_reason.Text)){Message("请填写申请原因与涉及范围。");return Task.CompletedTask;}
                    _requestText=$"店铺：{CurrentOperationsShop.Name}（{CurrentOperationsShop.Id}）\n事项：重开／迁移／经营交接核对\n拟核对日期：{_cutoff.Date:yyyy-MM-dd}（待确认）\n原因及范围：{_reason.Text.Trim()}\n当前首次期初：{(_state.InventoryEnabled?"已完成":"未完成")}\n请平台确认业务切点、停业窗口、未结订单与往来处理、差异依据及最终执行方案。原库存、资金、订单和会计记录全部保留；本说明不授权清零或重复入账。";
                    _request.Text=_requestText;Message("申请说明已生成，尚未提交到平台，也未改变营业或账务状态。");return Task.CompletedTask;
                }));
                Editor.Children.Add(_request);
                Editor.Children.Add(Action("复制申请说明，联系平台","OpeningCoordinationCopy",async ct=>
                {
                    if(string.IsNullOrEmpty(_requestText)){Message("请先生成协同申请说明。");return;}
                    await Clipboard.Default.SetTextAsync(_requestText);Message("已复制。请通过平台联系渠道提交并取得明确处理方案；复制不代表已提交或获批。");
                }));
                Editor.Children.Add(Text("上面的说明可供协商切点。需要线上留档时，请进入备份与数据恢复，选择期初差异核对与调整并提交申请；审批不会直接入账或重置账套。"));
                Editor.Children.Add(Link("提交平台核对与调整申请","OpeningCoordinationOnline","ShopBackups"));
            }
        }
    }
}
