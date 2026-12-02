using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace eShop.WebApp.UnitTests;
public sealed partial class CommerceBackend
{
    public decimal OperationStock {get;private set;}=5;
    public List<(string Actor,int Shop,string Path,string Key,JsonNode? Body)> OperationWrites {get;}=[];
    private readonly Dictionary<string,JsonNode?> operationResults=[];
    public bool LoseNextOperationResponse {get;set;}
    public int OperationQuotes {get;private set;}
    public bool PosShiftClosed {get;set;}
    public bool RejectNextPosSale {get;set;}
    public int PosReadDelayMilliseconds {get;set;}
    public long PrintProductId {get;set;}=7;
    public static readonly Guid PrintReceiptLine=Guid.Parse("77777777-7777-7777-7777-777777777701");
    private async Task<HttpResponseMessage?> RespondOperationsAsync(string subject,int shop,string route,HttpRequestMessage request){
        if(!route.StartsWith("api/shop/",StringComparison.Ordinal)||route.EndsWith("capabilities",StringComparison.Ordinal))return null;
        if(subject=="bob"&&shop==20&&route=="api/shop/pos/permissions")return Json(new[]{"pos.cashier"});
        if(subject!="alice"||shop!=10)return new(HttpStatusCode.Forbidden);
        if(request.Method==HttpMethod.Get){
            if(route=="api/shop/inventory/balances")return Json(new{pageIndex=0,pageSize=20,count=1,data=new[]{new{productId=7,name="本店青茶",warehouseId=1,quantityOnHand=OperationStock,quantityAvailable=OperationStock}}});
            if(route=="api/shop/inventory/warehouses")return Json(new[]{new{id=1,code="main",name="本店仓库",isDefault=true,isActive=true}});
            if(route=="api/shop/purchases/1")return Json(new{id=1,purchaseOrderKey=Guid.NewGuid(),orderNumber="PO-1",rowVersion=3,supplierId=2,warehouseId=1,orderDate="2026-11-26",lines=new[]{new{id=4,productId=PrintProductId,productName="本店青茶",quantity=3,unitPrice=2,taxRate=0,discountAmount=0}}});
            if(route=="api/shop/purchase-receipts/2")return Json(new{id=2,receiptNumber="GR-2",purchaseOrderId=1,warehouseId=1,lines=new[]{new{id=3,lineKey=PrintReceiptLine,purchaseOrderLineId=4,productId=PrintProductId,quantity=3,batchNo="B-26",productionDate="2026-11-01",expiryDate="2027-11-01"}}});
            if(route=="api/shop/purchases")return Json(new{pageIndex=0,pageSize=20,count=1,data=new[]{new{id=1,orderNumber="PO-1",supplierName="本店供货商",statusLabel="草稿",totalAmount=6}}});
            if(route=="api/shop/pos/terminals"){
                if(PosReadDelayMilliseconds>0)await Task.Delay(PosReadDelayMilliseconds);
                return Json(new[]{new{id=2,name="一号收银台",warehouseId=1}});
            }
            if(route=="api/shop/pos/terminals/2/shift")return PosShiftClosed?Json(new{shift=(object?)null}):Json(new{shift=new{id=11,terminalId=2,openingCash=100}});
            if(route=="api/shop/pos/products")return Json(new[]{new{id=7,name="本店青茶",price=2m,barcode="6900000000001",sku="TEA-7",trackInventory=true,available=OperationStock,category="茶饮"}});
            if(route=="api/shop/pos/shifts/11/summary")return Json(new{id=11,openingCash=100,expectedCash=106,revision="shift-summary-v3"});
            if(route=="api/shop/accounting/trial-balance")return Json(new{period="2026-11",isBalanced=true});
            if (route == "api/shop/accounting/accounts")
                return Json(new[] {
                    new { accountCode = "1001", name = "库存现金", isActive = true, isLeaf = true },
                    new { accountCode = "1002", name = "银行存款", isActive = true, isLeaf = true },
                    new { accountCode = "3101", name = "实收资本", isActive = true, isLeaf = true }
                });
            if(route=="api/shop/accounting/reports/trial-balance/export")return new(HttpStatusCode.OK){Content=new StringContent("科目,借方,贷方\n现金,6,0",System.Text.Encoding.UTF8,"text/csv")};
            return Json(Array.Empty<object>());
        }
        if(route=="api/shop/pos/quote"){
            OperationQuotes++;var input=JsonNode.Parse(await request.Content!.ReadAsStringAsync());if(PosShiftClosed||input?["shiftId"]?.GetValue<int>()!=11)return new(HttpStatusCode.Conflict);
            return Json(new{amount=6,subtotal=6,discount=0,state="Preview"});
        }
        var key=request.Headers.TryGetValues("Idempotency-Key",out var keys)?keys.Single():"";
        if(route=="api/shop/pos/sales"&&RejectNextPosSale){RejectNextPosSale=false;return new(HttpStatusCode.Conflict){Content=JsonContent.Create(new{detail="库存已变化，请重新核对。"})};}
        if(key.Length==0)return new(HttpStatusCode.BadRequest);
        if(operationResults.TryGetValue(key,out var saved))return Json(saved);
        var body=request.Content is null?null:JsonNode.Parse(await request.Content.ReadAsStringAsync());
        if(route=="api/shop/inventory/adjustments"){
            var line=body!["lines"]!.AsArray().Single()!;if(line["productId"]!.GetValue<int>()!=7||body["warehouseId"]!.GetValue<int>()!=1)return new(HttpStatusCode.BadRequest);
            OperationStock+=line["quantity"]!.GetValue<decimal>();
        }
        if(route=="api/shop/purchases/1"&&body?["rowVersion"]?.GetValue<int>()!=3)return new(HttpStatusCode.Conflict);
        OperationWrites.Add((subject,shop,route,key,body?.DeepClone()));var result=JsonNode.Parse("{\"statusLabel\":\"已处理\"}");operationResults[key]=result;
        if(LoseNextOperationResponse){LoseNextOperationResponse=false;throw new HttpRequestException("Synthetic response lost after commit");}
        return Json(result);
    }
}
