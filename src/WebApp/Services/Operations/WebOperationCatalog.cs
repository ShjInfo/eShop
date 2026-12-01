using eShop.Shop.API;

namespace eShop.WebApp.Services.Operations;

public sealed record WebOperationAction(string Key,string Title,string Path,Type? Body=null,string Method="POST",bool Selected=false,string[]? Roles=null,string[]? Fields=null,int[]? WriteModes=null,string? BodySource=null,string? BodySourceField=null,string[]? Views=null,bool ReplaySafe=false,string? Permission=null);
public sealed record WebOperationView(string Key,string Title,string Path,string[]? Filters=null,string IdField="id",string? Detail=null,string? DataField=null,string[]? RequiredFilters=null,string[]? Roles=null);
public sealed record WebOperationModule(string Key,string Title,string Group,WebOperationView[] Views,WebOperationAction[] Actions,string[]? Roles=null,bool TenantStateRequired=true);
public static partial class WebOperationCatalog
{
    public static readonly WebOperationModule[] Modules=Build();
    public static WebOperationModule Module(string key)=>Modules.SingleOrDefault(x=>x.Key==key)??throw new KeyNotFoundException("没有此经营功能。");
    public static string Url(string module,string? view=null,string? id=null)=>"/operations/work/"+module+(view is null?"":"?view="+Uri.EscapeDataString(view))+(id is null?"":(view is null?"?":"&")+"id="+Uri.EscapeDataString(id));
    private static WebOperationModule[] Build(){
        WebOperationView V(string key,string title,string path,string[]? filters=null,string id="id",string? detail=null)=>new(key,title,"api/shop/"+path,filters,id,detail is null?null:"api/shop/"+detail);
        WebOperationAction A<T>(string key,string title,string path,bool selected=false,string method="POST",params string[] roles)=>new(key,title,"api/shop/"+path,typeof(T),method,selected,roles.Length==0?["Owner"]:roles);
        WebOperationAction N(string key,string title,string path,bool selected=true,params string[] roles)=>new(key,title,"api/shop/"+path,null,"POST",selected,roles.Length==0?["Owner"]:roles);
        var filter=new[]{"search","status","from","to"};
        WebOperationModule[] modules=[
            ..CommerceModules(),
            ..AdministrationModules(),
            ..PointOfSaleModules(),
            new("inventory","库存与调整","进销存",[V("balances","库存余额","inventory/balances",["search","warehouseId","lowStock"]),V("ledger","商品流水","inventory/ledger",["productId","warehouseId","from","to"]) with{RequiredFilters=["productId"]},V("reservations","库存预留","inventory/reservations",["status"]),V("warehouses","仓库","inventory/warehouses")],[A<ShopInventoryAdjustmentRequest>("adjust","库存调整","inventory/adjustments") with{ReplaySafe=true},N("expire","释放过期预留","inventory/reservations/expire",false)]),
            new("orders","订单与发货","订单与收银",[V("orders","订单列表","orders",["search","status","paymentStatus","deliveryStatus","from","to"],detail:"orders/{id}")],[A<ShopSalesDeliveryRequest>("deliver","确认发货","orders/{id}/deliveries",true),A<ShopSalesReturnRequest>("return","登记退货","orders/{id}/returns",true),N("complete","完成订单","orders/{id}/complete")]),
            new("returns","销售退货","订单与收银",[V("returns","退货记录","returns")],[]),
            new("refunds","订单退款核对","财务",[V("order","按销售单查询退款","refunds/orders/{orderId}",["orderId"])],[],["Owner","Accountant"]),
            new("settlements","结算与线下收款对账","财务",[V("settlements","结算单","settlements",["orderId","differenceStatus"],"settlementKey","settlements/{id}"),V("collections","线下收款","settlements/orders/{orderId}/cash-collections",["orderId"],"collectionKey")],[A<ShopSettlementResolution>("resolve","确认结算差异","settlements/{id}/difference/resolve",true,"POST","Owner","Accountant") with{Views=["settlements"]},A<ShopSettlementCollectionResolution>("reconcile","线下收款对账","settlements/cash-collections/{id}/reconcile",true,"POST","Owner","Accountant") with{Views=["collections"]}],["Owner","Accountant","Cashier"]),
            new("purchases","采购管理","进销存",[V("purchases","采购单","purchases",["search","status","supplierId","warehouseId"],detail:"purchases/{id}")],[A<ShopPurchaseOrderCreateRequest>("create","新建采购单","purchases",roles:["Owner","Purchaser"]),A<ShopPurchaseOrderUpdateRequest>("edit","修改采购草稿","purchases/{id}",true,"PUT","Owner","Purchaser"),A<ShopPurchaseOrderTransitionRequest>("submit","提交采购单","purchases/{id}/submit",true,"POST","Owner","Purchaser"),A<ShopPurchaseOrderTransitionRequest>("approve","审核采购单","purchases/{id}/approve",true),A<ShopPurchaseOrderTransitionRequest>("cancel","取消采购单","purchases/{id}/cancel",true),A<ShopPurchaseOrderTransitionRequest>("close","关闭采购单","purchases/{id}/close",true),A<ShopGoodsReceiptCreateRequest>("receive","登记收货","purchases/{id}/receipts",true,"POST","Owner","Warehouse")]),
            new("receipts","采购收货","进销存",[V("receipts","收货记录","purchases/{parentId}/receipts",["parentId"],detail:"purchase-receipts/{id}")],[N("post","收货入库","purchase-receipts/{id}/post",roles:["Owner","Warehouse"]),A<ShopPurchaseReturnCreateRequest>("return","登记采购退货","purchase-receipts/{id}/returns",true)]),
            new("purchase-returns","采购退货","进销存",[V("returns","退货记录","purchase-receipts/{parentId}/returns",["parentId"],detail:"purchase-returns/{id}")],[N("post","退货出库","purchase-returns/{id}/post")]),
            new("stocktakes","库存盘点","进销存",[V("stocktakes","盘点单","inventory/stocktakes",["warehouseId","productId"],detail:"inventory/stocktakes/{id}")],[A<ShopStocktakeCreateRequest>("create","新建盘点单","inventory/stocktakes"),N("post","确认盘点入账","inventory/stocktakes/{id}/post")]),
            new("transfers","仓库调拨","进销存",[V("transfers","调拨单","inventory/transfers",["warehouseId","productId"],detail:"inventory/transfers/{id}")],[A<ShopStockTransferCreateRequest>("create","新建调拨单","inventory/transfers"),N("post","确认调拨","inventory/transfers/{id}/post")]),
            new("inventory-reports","库存报表","进销存",[V("summary","收发存汇总","reports/inventory/stock-summary",["warehouseId","productId","from","to"]),V("movement","出入库分析","reports/inventory/movement",["warehouseId","productId","sourceType","from","to"]),V("low","低库存","reports/inventory/low-stock",["warehouseId","productId"]),V("age","库龄","reports/inventory/age",["warehouseId","productId","asOf","ageBucket"]),V("expiry","效期预警","inventory/expiry",["warehouseId","productId","days"])],[]),
            new("payables","暂估应付","进销存",[V("payables","应付记录","payables",["supplierId","status","from","to"])],[]),
            new("funds","资金流","财务",[V("balances","账户余额","funds/balances",["accountId","from","to"]),V("transactions","资金流水","funds/transactions",["accountId","sourceType","from","to"]),V("accounts","资金账户","funds/accounts")],[A<ShopFundAccountCreate>("account","新增资金账户","funds/accounts"),A<ShopFundAccountUpdate>("edit-account","修改资金账户","funds/accounts",true,"PUT"),A<ShopFundPost>("receipt","登记收款","funds/receipts",roles:["Owner","Cashier"]),A<ShopFundPost>("payment","登记付款","funds/payments",roles:["Owner","Cashier"]),A<ShopFundReverse>("reverse","冲销资金流水","funds/transactions/{id}/reverse",true,"POST","Owner","Cashier")]),
            new("accounting","财务核算","财务",[V("accounts","会计科目","accounting/accounts"),V("mappings","业务科目映射","accounting/mappings",["year","month"]),V("opening","期初余额","accounting/opening-balances",["year","month"])],[A<ShopAccountMappingUpdate>("mapping","修改科目映射","accounting/mappings",true,"PUT"),A<ShopAccountingOpeningUpdate>("opening","保存期初余额","accounting/opening-balances")]),
            new("vouchers","会计凭证","财务",[V("vouchers","凭证列表","accounting/vouchers",["search","status","from","to"],"voucherKey","accounting/vouchers/{id}")],[A<ShopVoucherDraft>("create","填制凭证","accounting/vouchers"),N("post","凭证过账","accounting/vouchers/{id}/post"),A<ShopVoucherReversal>("reverse","红字冲销","accounting/vouchers/{id}/reverse",true),A<ShopVoucherCorrectionSubmit>("correction","申请分类更正","accounting/voucher-corrections"),A<ShopVoucherDocumentUpload>("document","添加原单附件","accounting/vouchers/{id}/documents",true)]),
            new("reports","核算报表","财务",[V("trial","试算平衡表","accounting/trial-balance",["year","month"]),V("income","利润表","accounting/income-statement",["year","month"]),V("balance","资产负债表","accounting/balance-sheet",["year","month"]),V("cashflow","现金流量表","accounting/cash-flow",["year","month"]),V("ledger","明细账","accounting/ledger",["accountId","from","to"])],[]),
            new("periods","月结","财务",[V("periods","会计期间","accounting/periods"),V("checks","结账检查","accounting/periods/{year}/{month}/close-check",["year","month"])],[N("close","确认月结","accounting/periods/{year}/{month}/close",false),A<ShopPeriodReopenRequest>("reopen","重新打开会计期间","accounting/periods/{year}/{month}/reopen")]),
            new("open-items","往来核销","财务",[V("payables","应付往来","accounting/open-items/payables",["asOf","partyId","includeClosed"]),V("receivables","应收往来","accounting/open-items/receivables",["asOf","partyId","includeClosed"]),V("payable-aging","应付账龄","accounting/open-items/payables/aging",["asOf","partyId"]),V("receivable-aging","应收账龄","accounting/open-items/receivables/aging",["asOf","partyId"])],[A<ShopOpenItemAllocationRequest>("payables","应付核销","accounting/open-items/payables/allocations"),A<ShopOpenItemAllocationRequest>("receivables","应收核销","accounting/open-items/receivables/allocations")]),
            new("pos-settings","收银设置","订单与收银",[V("terminals","收银台","pos/terminals"),V("day-cut","营业日切点","pos/day-cut"),V("loss","防损规则","pos/loss/rules"),V("log","防损记录","pos/loss/log",["type","from","to"]),V("approvals","待处理防损","pos/loss/approvals")],[A<PosTerminalInput>("terminal","新增收银台","pos/terminals"),A<PosDayCutChange>("day-cut","设置营业日切点","pos/day-cut",method:"PUT"),A<PosLossRules>("loss","保存防损规则","pos/loss/rules",method:"PUT"),A<PosLossDecision>("decision","处理防损审批","pos/loss/approvals/{id}",true)]),
            new("pos-shifts","开班与交班","订单与收银",[V("session","收银台与当前班次","pos/terminals",detail:"pos/terminals/{id}/shift"),V("shift","班次汇总","pos/shifts/{shiftId}/summary",["shiftId"],"shiftId","pos/shifts/{id}/summary"),V("day","营业日报","pos/days/{day}",["day"])],[A<PosOpenShift>("open","开班","pos/shifts",roles:["Owner","Cashier"]),A<PosCloseShift>("close","关班","pos/shifts/{id}/close",true,"POST","Owner","Cashier") with{Views=["shift"]},A<PosShiftHandover>("handover","交班核对","pos/shifts/{id}/handover",true,"POST","Owner","Cashier") with{Views=["shift"]}]),
            new("voucher-corrections","凭证分类更正","财务",[V("corrections","原凭证更正记录","accounting/vouchers/{voucherKey}/corrections",["voucherKey"],"correctionKey"),V("policy","复核规则","accounting/voucher-corrections/policy")],[A<ShopVoucherCorrectionReview>("review","复核更正申请","accounting/voucher-corrections/{id}/review",true,"POST","Owner","Accountant") with{Views=["corrections"]},A<ShopVoucherCorrectionPost>("post","更正入账","accounting/voucher-corrections/{id}/post",true) with{Views=["corrections"]}])
        ];
        return modules.Select(Constrain).ToArray();
    }
    private static WebOperationModule Constrain(WebOperationModule module){
        var roles=module.Roles??(module.Key switch{
            "accounting" or "vouchers" or "reports" or "periods" or "open-items" or "analysis" or "voucher-corrections"=>["Owner","Accountant","Viewer"],
            "funds"=>["Owner","Cashier","Accountant","Viewer"],
            "pos-settings"=>["Owner"],"pos-shifts"=>["Owner","Cashier"],_=>null
        });
        var actions=module.Actions.Select(a=>{
            var action=a;
            if(module.Key is "accounting" or "vouchers" or "open-items")action=action with{Roles=["Owner","Accountant"]};
            if(module.Key is "stocktakes" or "transfers" or "purchase-returns")action=action with{Roles=["Owner","Warehouse"]};
            if(module.Key=="funds"&&a.Key=="edit-account")action=action with{Views=["accounts"]};
            if(module.Key=="funds"&&a.Key=="reverse")action=action with{Views=["transactions"]};
            if(module.Key=="accounting"&&a.Key=="mapping")action=action with{Views=["mappings"],Fields=["debitAccountCode","creditAccountCode","taxAccountCode","auxiliary","isActive"]};
            if(module.Key=="accounting"&&a.Key=="opening")action=action with{Views=["opening"],BodySource="api/shop/accounting/opening-balances"};
            if(module.Key=="periods")action=action with{Views=["checks"]};
            if(module.Key=="vouchers"&&a.Key=="correction")action=action with{Selected=true};
            if(module.Key=="pos-settings"&&a.Key=="day-cut")action=action with{BodySource="api/shop/pos/day-cut"};
            if(module.Key=="pos-settings"&&a.Key=="loss")action=action with{BodySource="api/shop/pos/loss/rules"};
            if(module.Key=="pos-settings"&&a.Key=="decision")action=action with{Views=["approvals"]};
            if(module.Key=="backups"&&a.Key=="verify")action=action with{Views=["backups"]};
            if(module.Key=="backups"&&a.Key=="decision")action=action with{Views=["cases"]};
            if(module.Key=="financial-services"&&a.Selected)action=action with{Views=["cases"]};
            if(module.Key=="opening"&&a.Key=="order")action=action with{Views=["orders"]};
            if(module.Key=="pos-shifts"&&a.Key is "close" or "handover")action=action with{Permission="pos.close",ReplaySafe=true};
            if(module.Key=="pos-shifts"&&a.Key=="open")action=action with{ReplaySafe=true};
            if(module.Key=="pos"&&a.Key=="refund")action=action with{Permission="pos.refund"};
            return action;
        }).ToArray();
        if(module.Key=="pos-shifts")actions=[..actions,new("qr-reconcile","核对本班扫码款","api/shop/pos/shifts/{id}/qr-reconcile",typeof(PosQrReconcile),Selected:true,Roles:["Owner","Cashier"],Views:["shift"],ReplaySafe:true,Permission:"pos.close"),new("day-close","确认营业日日结","api/shop/pos/days/{day}",Roles:["Owner","Cashier"],Views:["day"],ReplaySafe:true,Permission:"pos.close")];
        if(module.Key=="funds")actions=[..actions,new("account-state","启用或停用资金账户","api/shop/funds/accounts/{id}/toggle",typeof(ShopFundAccountToggle),Selected:true,Roles:["Owner"],Views:["accounts"])];
        return module with{Roles=roles,Actions=actions};
    }
}
