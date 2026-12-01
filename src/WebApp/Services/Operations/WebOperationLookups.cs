using System.Text.Json.Nodes;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Operations;
public sealed record WebOperationOption(string Value,string Text);
public sealed class WebOperationLookups(WebStoreClient client,IHttpClientFactory clients)
{
    public async Task<IReadOnlyDictionary<string,WebOperationOption[]>> Load(WebOperationPage page,WebOperationField[] fields){
        IEnumerable<string> Keys(IEnumerable<WebOperationField> source)=>source.Where(f=>!f.Hidden).SelectMany(f=>new[]{f.Name}.Concat(Keys(f.Children)).Concat(f.Item is null?[]:Keys([f.Item])));
        var needed=Keys(fields).ToHashSet(StringComparer.OrdinalIgnoreCase);var tasks=new List<Task<(string[],WebOperationOption[])>>();var shop=page.Scope.Store.ShopId;
        void Read(string[] keys,string path,string id="id",string name="name"){
            if(!keys.Any(needed.Contains))return;
            tasks.Add(Get());async Task<(string[],WebOperationOption[])> Get(){
                try{var data=await client.OperationAsync(shop,path);var rows=data as JsonArray??(data as JsonObject)?["data"] as JsonArray??(data as JsonObject)?["items"] as JsonArray;
                    return(keys,rows?.OfType<JsonObject>().Where(r=>r[id] is not null).Select(r=>new WebOperationOption(r[id]!.ToString(),(r[name]?.ToString()??r[id]!.ToString())+" · "+r[id])).ToArray()??[]);
                }catch(Exception e)when(e is WebWorkspaceException or HttpRequestException or TaskCanceledException){return(keys,[]);}
            }
        }
        Read(["productId","productIds"],page.Module.Key=="pos"?"api/shop/pos/products?query=":"api/shop/purchasing/products?pageSize=100");
        Read(["warehouseId","fromWarehouseId","toWarehouseId","defaultWarehouseId"],"api/shop/inventory/warehouses");
        Read(["warehouseCode"],"api/shop/inventory/warehouses","code");
        Read(["supplierId"],"api/shop/purchasing/suppliers?pageSize=100");
        Read(["fundAccountId"],"api/shop/funds/accounts");
        Read(["terminalId"],"api/shop/pos/terminals");
        Read(["advisorId"],"@api/financial-services/advisors","personId");
        Read(["nextCashier"],$"api/shops/{shop}/staff/permissions","userId","displayName");
        Read(["qrId"],"api/shop/pos/payment-qrs?usable=true");
        if(needed.Contains("accountId"))Read(["accountId"],page.Module.Key=="funds"?"api/shop/funds/accounts":"api/shop/accounting/accounts");
        Read(["accountCode","debitAccountCode","creditAccountCode","taxAccountCode"],"api/shop/accounting/accounts","accountCode");
        var result=new Dictionary<string,WebOperationOption[]>(StringComparer.OrdinalIgnoreCase);foreach(var (keys,values) in await Task.WhenAll(tasks)){foreach(var key in keys)result[key]=values;}
        if(needed.Contains("shiftId")){
            try{
                var terminals=await client.OperationAsync(shop,"api/shop/pos/terminals") as JsonArray;var active=new List<WebOperationOption>();
                foreach(var terminal in terminals??[]){var id=terminal?["id"]?.ToString();if(!long.TryParse(id,out var terminalId)||terminalId<=0)continue;var shift=await client.OperationAsync(shop,$"api/shop/pos/terminals/{terminalId}/shift");if(shift?["shift"]?["id"] is {} shiftId)active.Add(new(shiftId.ToString(),(terminal?["name"]?.ToString()??"收银台")+" · 班次 "+shiftId));}
                result["shiftId"]=active.ToArray();
            }catch(Exception e)when(e is WebWorkspaceException or HttpRequestException or TaskCanceledException){result["shiftId"]=[];}
        }
        result["permissions"]=[new("pos.cashier","收银"),new("pos.refund","退款"),new("pos.price_override","改价"),new("pos.close","关班")];
        result["auxiliaryCode"]=eShop.Shop.API.ShopOpeningAuxiliaries.All.Select(x=>new WebOperationOption(x.Code,x.Category+" · "+x.Name)).ToArray();
        var dataObject=page.Data as JsonObject;
        void Local(string key,JsonNode? data,string value="id"){
            if(data is JsonArray rows)result[key]=rows.OfType<JsonObject>().Where(r=>r[value] is not null).Select(r=>new WebOperationOption(r[value]!.ToString(),r["productName"]?.ToString()??r["name"]?.ToString()??("明细 "+r[value]))).ToArray();
        }
        if(page.Module.Key=="orders"){Local("orderItemId",dataObject?["items"]);Local("deliveryItemId",dataObject?["deliveries"]);}
        if(page.Module.Key=="purchases")Local("purchaseOrderLineId",dataObject?["lines"]);
        if(page.Module.Key=="receipts")Local("goodsReceiptLineId",dataObject?["lines"]);
        if(page.Module.Key=="open-items")Local("itemKey",page.Data is JsonArray? page.Data:dataObject?["items"],"itemKey");
        if(needed.Contains("catalogTypeName")){
            var choices=new List<WebOperationOption>();
            try{
                var local=await client.OperationAsync(shop,"api/catalog/metadata/categories?pageSize=100") as JsonObject;
                foreach(var row in (local?["data"] as JsonArray??[]).OfType<JsonObject>())if(row["name"] is {} name)choices.Add(new(name.ToString(),"本店 · "+(row["path"]?.ToString()??name.ToString())));
            }catch(Exception e)when(e is WebWorkspaceException or HttpRequestException or TaskCanceledException){}
            try{
                var templates=await WebCategoryTemplates.ReadAsync(clients);var byId=templates.ToDictionary(c=>c.Id);
                choices.AddRange(templates.Select(c=>new WebOperationOption(WebCategoryTemplates.Path(c,byId),"平台模板 · "+WebCategoryTemplates.Path(c,byId))));
            }catch(Exception e)when(e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException){}
            result["catalogTypeName"]=choices.DistinctBy(c=>c.Value,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        return result;
    }
}
