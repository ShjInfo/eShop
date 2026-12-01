using System.Text.Json;
using CommunityToolkit.Maui.Storage;
using eShop.ClientApp.Services.Help;
using eShop.ClientApp.Services.Shops;
using eShop.Shop.API;

namespace eShop.ClientApp.Views;

public sealed partial class ShopInventoryOpeningView : ShopFinancePage
{
    protected override bool CompactWorkspace => true;
    protected override string NavigationSection => "shop-finance-inventory";
    private Entry _warehouse = new() { Text="主仓库",AutomationId="OpeningWarehouse",MaxLength=30 };
    private ShopOpeningResult _preview;
    private ShopCapabilitiesDto _state;
    private int _ordersPage;

    public ShopInventoryOpeningView(ShopRegistrationService service,IShopService direct)
        :base(service,direct,HelpKeys.InventoryOpening,"店主开店向导",paginated:false) { _aiGuidance=service; }
    protected override void ResetShop()
    {
        _preview=null;_state=null;_ordersPage=0;_unreviewedOpeningOrders=null;_warehouse.Text="主仓库";ResetWizard();
    }
    protected override async Task LoadPageAsync(int page,CancellationToken ct)
    {
        _state=await Get<ShopCapabilitiesDto>("/capabilities",ct);
        ct.ThrowIfCancellationRequested();
        if(!_state.InventoryEnabled)
        {
            if(Role=="Owner")await LoadWizardAsync(ct);
            else Editor.Children.Add(Text("请由本店店主完成开店设置。"));
            return;
        }
        Editor.Children.Add(Heading($"{CurrentOperationsShop.Name} · 已完成开店设置"));
        Editor.Children.Add(Text("库存已启用，开店向导不再自动出现。后续通过入库、退货和盘点单维护库存，不重复初始化。"));
        if(_state.WriteMode!=0&&Role=="Owner")Editor.Children.Add(Action("恢复正常营业","OpeningNormalMode",token=>ChangeModeAsync(0,token)));
        Editor.Children.Add(Action("库存对账","OpeningReconcile",async token=>
        {
            var result=await Get<ShopInventoryReconciliation>("/inventory/reconciliation",token);
            Message($"对账完成：库存差异 {result.MismatchCount} 项，零成本待核实 {result.MissingCostCount} 项。");
        }));
        Editor.Children.Add(Action("保存期初快照","OpeningExport",async token=>
        {
            var lines=await Get<ShopOpeningLine[]>("/inventory/opening/export?format=json",token);
            var bytes=JsonSerializer.SerializeToUtf8Bytes(lines,ShopOperationsJsonContext.Default.ShopOpeningLineArray);
            using var stream=new MemoryStream(bytes,false);
            var saved=await FileSaver.Default.SaveAsync($"库存期初-{CurrentOperationsShop.Id}.json",stream,token);
            Message(saved.IsSuccessful?"期初快照已保存。":"未保存期初快照，可重试。");
        }));
    }
    private static string WarehouseDisplay(string code)=>code=="MAIN"?"主仓库":code;
    private string Warehouse()=>string.IsNullOrWhiteSpace(_warehouse.Text)||_warehouse.Text.Trim()=="主仓库"?"MAIN":_warehouse.Text.Trim();
    private async Task ChangeModeAsync(int mode,CancellationToken ct)
    {
        CaptureDraft();
        if(_dirty)await SaveDraftAsync(ct);
        await Post<ShopMaintenanceRequest,ShopCapabilitiesDto>("/maintenance",new(mode,"店主办理开店向导"),Guid.NewGuid().ToString("N"),ct);
        _preview=null;_wizardAck=false;await RefreshAsync(ct);
    }
    private async Task LoadOrdersAsync(int page,CancellationToken ct)
    {
        var orders=await Get<ShopOpeningOrderPage>($"/inventory/opening/orders?pageIndex={page}&pageSize=20",ct);
        ct.ThrowIfCancellationRequested();_ordersPage=page;
        var orderRows=_openingOrderRows??Rows;
        orderRows.Children.Clear();orderRows.Children.Add(Heading($"待处理订单核对 · 共{orders.Count}单"));
        if(orders.Count==0)orderRows.Children.Add(Text("没有待处理订单，可核对汇总。"));
        foreach(var order in orders.Data)
        {
            var choice=new Picker {Title="核对结果",ItemsSource=new[]{"保留预留（仍需发货）","忽略（不再履约）","已发货"},SelectedIndex=order.Decision switch {"Reserve"=>0,"Ignore"=>1,"AlreadyShipped"=>2,_=>-1}};
            var reason=new Entry {Placeholder="填写核对原因",MaxLength=500,Text=order.Reason};
            orderRows.Children.Add(Text($"{order.OrderNumber} · 金额 {order.PayableAmount:N2}"));orderRows.Children.Add(choice);orderRows.Children.Add(reason);
            orderRows.Children.Add(Action("保存本单核对结果",$"OpeningReview{order.ShopOrderId}",async token=>
            {
                if(choice.SelectedIndex<0||string.IsNullOrWhiteSpace(reason.Text))throw new FormatException("请选择核对结果并填写原因。");
                await Post<ShopOpeningOrderReviewRequest,ShopOpeningOrderDto>($"/inventory/opening/orders/{order.ShopOrderId}/review",new(new[]{"Reserve","Ignore","AlreadyShipped"}[choice.SelectedIndex],reason.Text.Trim()),null,token);
                CaptureDraft();_draft=_draft with {Finance=_draft.Finance with {OrdersConfirmed=false,EquityConfirmed=false}};
                DraftChanged();await RefreshOpeningOrderCheckAsync(token);RenderWizard();await LoadOrdersAsync(_ordersPage,token);
                Message("本单核对已保存，请在第三步确认全部订单及款项已核对。");
            }));
        }
        if(page>0)orderRows.Children.Add(Action("上一页订单","OpeningPreviousOrders",token=>LoadOrdersAsync(_ordersPage-1,token)));
        if((page+1L)*20<orders.Count)orderRows.Children.Add(Action("下一页订单","OpeningNextOrders",token=>LoadOrdersAsync(_ordersPage+1,token)));
    }
}
