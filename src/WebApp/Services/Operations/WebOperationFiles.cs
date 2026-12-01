using System.Net;
using System.Text.Json.Nodes;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;

namespace eShop.WebApp.Services.Operations;
public static class WebOperationFiles
{
    public static void MapOperationFiles(this WebApplication app){
        app.MapGet("/operations/work/{module}/file/{kind}",async(string module,string kind,HttpContext http,WebOperationService service,WebStoreClient client)=>{
            http.Response.Headers.CacheControl="private, no-store";http.Response.Headers["X-Content-Type-Options"]="nosniff";
            try{
                var page=await service.Read(module,http.Request.Query["view"],http.Request.Query["id"],http.Request.Query);
                var id=page.Id;var format=http.Request.Query["format"].ToString();string path;string name;
                if(module=="reports"&&kind=="export"&&format is "csv" or "xlsx" or "pdf"){
                    var report=page.View.Key switch{"trial"=>"trial-balance","income"=>"income-statement","balance"=>"balance-sheet","cashflow"=>"cash-flow","ledger"=>"ledger",_=>throw new KeyNotFoundException()};
                    path="api/shop/accounting/reports/"+report+"/export?format="+format+"&"+string.Join("&",page.Filters.Where(p=>p.Key is "period" or "from" or "to" or "accountId" or "auxiliary").Select(p=>Uri.EscapeDataString(p.Key)+"="+Uri.EscapeDataString(p.Value)));name=page.Module.Title+"."+format;
                }else if(module=="inventory-reports"&&page.View.Key=="expiry"&&kind=="export"&&format is "csv" or "xlsx"){
                    path="api/shop/inventory/expiry/export?format="+format+"&"+string.Join("&",page.Filters.Where(p=>p.Key is "warehouseId" or "productId" or "days").Select(p=>Uri.EscapeDataString(p.Key)+"="+Uri.EscapeDataString(p.Value)));name="效期预警."+format;
                }else if(module=="backups"&&kind=="key"){
                    var key=await client.OperationAsync(page.Scope.Store.ShopId,$"@api/shop-recovery/{page.Scope.Store.ShopId}/key");
                    return (IResult)Results.File(System.Text.Encoding.UTF8.GetBytes(key?.ToJsonString()??throw new KeyNotFoundException()),"application/json","本店备份恢复密钥.json");
                }else if(module=="opening"&&kind=="export"&&format is "csv" or "json"){path="api/shop/inventory/opening/export?format="+format;name="期初库存."+format;}
                else if(module=="pos"&&kind=="receipt"&&long.TryParse(id,out var order)&&order>0){path=$"api/shop/pos/sales/{order}/receipt.pdf";name="购物小票.pdf";}
                else if(module=="pos-shifts"&&page.View.Key=="day"&&kind=="export"){path=WebOperationService.Path("api/shop/pos/days/{day}/csv",null,page.Filters);name="收银营业日报.csv";}
                else if(module=="payment-qrs"&&kind=="image"&&long.TryParse(id,out var qr)&&qr>0){path=$"api/shop/pos/payment-qrs/{qr}/image";name="收款码.png";}
                else if(module=="vouchers"&&kind=="document"&&Guid.TryParse(id,out var voucher)&&Guid.TryParse(http.Request.Query["document"],out var doc)){
                    var file=await client.OperationAsync(page.Scope.Store.ShopId,$"api/shop/accounting/vouchers/{voucher}/documents/{doc}")??throw new KeyNotFoundException();
                    return (IResult)Results.File(Convert.FromBase64String(file["data"]!.ToString()),"application/octet-stream",Path.GetFileName(file["fileName"]!.ToString()));
                }else if(module=="suppliers"&&long.TryParse(id,out var supplier)&&supplier>0&&kind is "business-license" or "tax-registration" or "production-license" or "inspection-report"){path=$"api/catalog/suppliers/{supplier}/documents/{kind}";name=kind;}
                else return Results.NotFound();
                var download=await client.OperationFileAsync(page.Scope.Store.ShopId,path);
                return Results.File(download.Bytes,download.Mime,Path.GetFileName(download.Name??name));
            }catch(WebWorkspaceException e){return Results.Problem(e.Message,statusCode:(int)e.Status);}
            catch(KeyNotFoundException){return Results.NotFound();}
        }).RequireAuthorization();
    }
}
