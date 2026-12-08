using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.WebApp.Services.Operations;
public sealed record WebOperationScope(WebStoreScope Store,string Role,int WriteMode,bool InventoryEnabled,bool OpeningCompleted,Guid Actor,string[]? PosPermissions=null);
public sealed record WebOperationIntent(string Subject,int ShopId,string Module,string View,string Action,string? Id,Dictionary<string,string> Filters,string Body,string RequestKey,DateTimeOffset Expires,string Phase,string? Quote=null);
public sealed record WebOperationPage(WebOperationScope Scope,WebOperationModule Module,WebOperationView View,Dictionary<string,string> Filters,JsonNode? Data,string? Id);
public sealed class WebOperationService(WebWorkspaceContext workspace,WebStoreContext context,WebStoreClient client,IDataProtectionProvider protection,IHttpContextAccessor accessor,WebOperationReceipts receipts)
{
    private readonly IDataProtector protector=protection.CreateProtector("eShop.WebApp.BusinessOperation.v1");
    private static readonly JsonSerializerOptions ProtectedIntentJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public async Task<WebOperationScope> Scope(bool tenantRequired=true){
        var state=await workspace.GetAsync();
        var account=accessor.HttpContext?.Items[WebSessionEvents.AccountKey] as WebAccount??throw new WebWorkspaceException(HttpStatusCode.Unauthorized,"请重新登录。");
        if(state.OperationShop is not{} shop||state.OperationsError is not null)throw new WebWorkspaceException(HttpStatusCode.Forbidden,state.OperationsError??"当前账号没有本店经营权限。");
        if(!tenantRequired)return new(new(context.Account().Subject,shop.Id,shop.Name),shop.Role!,-1,false,false,account.PersonGuid);
        var caps=await client.OperationAsync(shop.Id,"api/shop/capabilities")??throw new WebWorkspaceException(HttpStatusCode.ServiceUnavailable,"暂时不能核验本店权限。");
        var role=caps["role"]?.ToString();if(role!=shop.Role)throw new WebWorkspaceException(HttpStatusCode.Forbidden,"店铺岗位已变化，请重新打开经营页。");
        var permissions=role=="Cashier"?(await client.OperationAsync(shop.Id,"api/shop/pos/permissions"))?.Deserialize<string[]>(WebOperationFields.Json):null;
        return new(new(context.Account().Subject,shop.Id,shop.Name),role!,caps["writeMode"]!.GetValue<int>(),caps["inventoryEnabled"]!.GetValue<bool>(),caps["openingCompleted"]!.GetValue<bool>(),account.PersonGuid,permissions);
    }
    public async Task<WebOperationPage> Read(string module,string? view,string? id,IQueryCollection query){
        var definition=WebOperationCatalog.Module(module);var scope=await Scope(definition.TenantStateRequired);var selected=definition.Views.FirstOrDefault(v=>v.Key==view)??definition.Views[0];
        if(definition.Roles is not null&&!definition.Roles.Contains(scope.Role,StringComparer.Ordinal))throw new WebWorkspaceException(HttpStatusCode.Forbidden,"当前岗位不能进入此经营功能。");
        if(selected.Roles is not null&&!selected.Roles.Contains(scope.Role,StringComparer.Ordinal))throw new WebWorkspaceException(HttpStatusCode.Forbidden,"当前岗位不能查看此资料。");
        var filters=Filters(selected,query);filters["shop"]=scope.Store.ShopId.ToString(CultureInfo.InvariantCulture);JsonNode? data;
        if((selected.RequiredFilters??[]).Any(k=>!filters.ContainsKey(k)))return new(scope,definition,selected,filters,null,id);
        if((string.IsNullOrWhiteSpace(id)||selected.Detail is null)&&Regex.Matches(selected.Path,"\\{([a-zA-Z]+)\\}").Any(m=>!filters.ContainsKey(m.Groups[1].Value)))return new(scope,definition,selected,filters,null,id);
        if(!string.IsNullOrWhiteSpace(id)&&selected.Detail is not null)data=await client.OperationAsync(scope.Store.ShopId,Path(selected.Detail,id,filters));
        else{
            try{data=await client.OperationAsync(scope.Store.ShopId,WithQuery(Path(selected.Path,id,filters),filters));}
            catch(WebWorkspaceException e)when(module=="pos-shifts"&&selected.Key=="day"&&e.Status==HttpStatusCode.NotFound){data=new JsonObject{["message"]=e.Message};}
            if(selected.DataField is not null)data=WebOperationFields.Find(data,selected.DataField)?.DeepClone();
            if(!string.IsNullOrWhiteSpace(id)){
                var rows=data as JsonArray??(data as JsonObject)?["data"] as JsonArray??(data as JsonObject)?["items"] as JsonArray;
                data=rows?.OfType<JsonObject>().FirstOrDefault(row=>WebOperationFields.Find(row,selected.IdField)?.ToString()==id)?.DeepClone()??throw new WebWorkspaceException(HttpStatusCode.NotFound,"本店记录不存在或已变化。");
            }
        }
        if(string.IsNullOrWhiteSpace(id)&&selected.Detail is not null&&WebOperationFields.Find(data,selected.IdField) is {} singletonId)id=singletonId.ToString();
        if(module=="pos-shifts"&&selected.Key=="shift")id=filters.GetValueOrDefault("shiftId");
        return new(scope,definition,selected,filters,data,id);
    }
    public static bool CanWrite(WebOperationScope scope,WebOperationAction action,string? view=null)=>(action.WriteModes??[0]).Contains(scope.WriteMode)&&(action.Roles??["Owner"]).Contains(scope.Role,StringComparer.Ordinal)&&(view is null||action.Views is null||action.Views.Contains(view,StringComparer.Ordinal))&&(scope.Role=="Owner"||action.Permission is null||scope.PosPermissions?.Contains(action.Permission,StringComparer.Ordinal)==true);
    public async Task<string> FormTokenAsync(WebOperationPage page,WebOperationAction action){
        JsonNode? loaded=null;
        if(action.BodySource is not null){loaded=await client.OperationAsync(page.Scope.Store.ShopId,WithQuery(Path(action.BodySource,page.Id,page.Filters),page.Filters));if(action.BodySourceField is not null){loaded=WebOperationFields.Find(loaded,action.BodySourceField)?.DeepClone();if(loaded is null)throw new WebWorkspaceException(HttpStatusCode.Conflict,"请先完成前一步设置；收银台需要先开班。");}}
        return FormToken(page,action,loaded);
    }
    private string FormToken(WebOperationPage page,WebOperationAction action,JsonNode? loaded){
        if(action.Selected&&string.IsNullOrWhiteSpace(page.Id))throw new InvalidOperationException("请先打开业务记录。");
        var source=WebOperationFields.Unwrap(loaded??page.Data) as JsonObject;
        var body=action.Body is null?new JsonObject():WebOperationFields.New(action.Body,loaded??(!action.Selected?null:page.Data));
        if(body.ContainsKey("expectedVersion"))body["expectedVersion"]=source?["version"]?.DeepClone()??body["expectedVersion"]?.DeepClone();
        if(body.ContainsKey("expectedRevision"))body["expectedRevision"]=source?["revision"]?.DeepClone()??body["expectedRevision"]?.DeepClone();
        if(action.Body==typeof(eShop.Shop.API.PosShiftHandover)&&body["close"] is JsonObject close)close["expectedRevision"]=source?["revision"]?.DeepClone();
        if(action.Body==typeof(eShop.Shop.API.ShopAccountingOpeningUpdate))body["revision"]=source?["period"]?["openingRevision"]?.DeepClone()??0;
        if(body.ContainsKey("shiftId")&&action.BodySourceField=="shift")body["shiftId"]=source?["id"]?.DeepClone()??body["shiftId"]?.DeepClone();
        if(action.Body==typeof(eShop.Shop.API.ShopOpeningBridgeRequest)&&source is not null)body["input"]=WebOperationFields.New(typeof(eShop.Shop.API.ShopOpeningBridgeInput),source);
        if(action.Selected&&body.ContainsKey("productIds")&&source?["products"] is JsonArray products)body["productIds"]=new JsonArray(products.Select(p=>p?["id"]?.DeepClone()).ToArray());
        var filters=new Dictionary<string,string>(page.Filters);
        foreach(var key in new[]{"revision","rowVersion","version"})if(action.Selected&&source?[key] is {} version)filters[key]=version.ToString();
        if(body.ContainsKey("originalVoucherKey")&&page.Id is not null)body["originalVoucherKey"]=page.Id;
        if(page.Module.Key=="opening"&&body.ContainsKey("dryRun")){
            body["dryRun"]=action.Key=="preview";body["draftRevision"]=source?["revision"]?.DeepClone();body["warehouseCode"]=source?["warehouseCode"]?.DeepClone();
        }
        if(body.ContainsKey("year"))body["year"]=int.Parse(page.Filters.GetValueOrDefault("year",DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Year.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture);
        if(body.ContainsKey("month"))body["month"]=int.Parse(page.Filters.GetValueOrDefault("month",DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Month.ToString(CultureInfo.InvariantCulture)),CultureInfo.InvariantCulture);
        return Seal(new(page.Scope.Store.Subject,page.Scope.Store.ShopId,page.Module.Key,page.View.Key,action.Key,page.Id,filters,body.ToJsonString(),Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.AddMinutes(30),"edit"));
    }
    public WebOperationIntent Inspect(string token)=>ReadToken(token);
    public async Task<(WebOperationIntent Intent,WebOperationScope Scope,WebOperationAction Action)> Validate(string token,string module,string phase){
        var intent=ReadToken(token);var scope=await Scope(WebOperationCatalog.Module(module).TenantStateRequired);
        if(intent.Module!=module||intent.Phase!=phase||intent.Expires<DateTimeOffset.UtcNow||intent.Subject!=scope.Store.Subject||intent.ShopId!=scope.Store.ShopId)throw new WebWorkspaceException(HttpStatusCode.Conflict,"账号、店铺或操作页面已变化，请重新打开记录。");
        var action=WebOperationCatalog.Module(module).Actions.SingleOrDefault(a=>a.Key==intent.Action)??throw new WebWorkspaceException(HttpStatusCode.BadRequest,"此操作不存在。");
        if(!CanWrite(scope,action,intent.View))throw new WebWorkspaceException(HttpStatusCode.Forbidden,scope.WriteMode==0?"当前岗位不能执行这项操作。":"当前店铺处于期初或只读状态，暂不能办理此操作。");
        if(action.Selected&&string.IsNullOrWhiteSpace(intent.Id))throw new WebWorkspaceException(HttpStatusCode.BadRequest,"请先打开本店的业务记录。");
        return(intent,scope,action);
    }
    public async Task<string> Review(string token,string module,IFormCollection form){
        var (intent,scope,action)=await Validate(token,module,"edit");
        var body=action.Body is null?new JsonObject():WebOperationFields.Bind(Schema(action,scope),JsonNode.Parse(intent.Body)!.AsObject(),form);
        if(action.Body==typeof(eShop.Shop.API.ShopVoucherDraft))
        {
            var documents=await WebShopVoucherEvidence.ReadDocumentsAsync(form,(body["lines"] as JsonArray)?.Count??0,accessor.HttpContext!.RequestAborted);
            if(documents.Length>0)body["documents"]=JsonSerializer.SerializeToNode(documents,WebOperationFields.Json);
        }
        if(action.Body is not null){var typed=JsonSerializer.Deserialize(body.ToJsonString(),action.Body,WebOperationFields.Json)??throw new FormatException("业务请求不完整。");body=JsonSerializer.SerializeToNode(typed,action.Body,WebOperationFields.Json)!.AsObject();}
        JsonNode? quote=null;
        if(action.Body==typeof(eShop.Shop.API.PosSaleInput)||action.Body==typeof(eShop.Shop.API.PosCustomerCheckoutInput)){
            var sale=action.Body==typeof(eShop.Shop.API.PosSaleInput)?body.Deserialize<eShop.Shop.API.PosSaleInput>(WebOperationFields.Json):null;
            var checkout=action.Body==typeof(eShop.Shop.API.PosCustomerCheckoutInput)?body.Deserialize<eShop.Shop.API.PosCustomerCheckoutInput>(WebOperationFields.Json):null;
            var saleScope=new eShop.Shop.API.PosSaleScope(scope.Store.ShopId,scope.Actor);
            var input=checkout is not null?checkout with{Scope=saleScope}:new eShop.Shop.API.PosCustomerCheckoutInput(sale!.SaleKey,sale.ShiftId,sale.MemberCode??"",sale.Lines,0,sale.CouponCode,sale.RedeemPoints,saleScope);
            quote=await client.OperationAsync(scope.Store.ShopId,"api/shop/pos/quote",HttpMethod.Post,JsonSerializer.SerializeToNode(input,WebOperationFields.Json));
            body["expectedAmount"]=quote?["amount"]?.DeepClone()??throw new FormatException("未取得本店收银核对金额。");body["scope"]=JsonSerializer.SerializeToNode(saleScope,WebOperationFields.Json);
            // POS 的幂等键同时是销售单键；后端 /pos/sales 会校验它与请求头一致。
            body["saleKey"]=Guid.Parse(intent.RequestKey);
        }
        return Seal(intent with{Body=body.ToJsonString(ProtectedIntentJson),Phase="review",Quote=quote?.ToJsonString()});
    }
    public async Task<JsonNode?> Execute(string token,string module){
        var (intent,scope,action)=await Validate(token,module,"review");
        if(action.Body==typeof(WebSupplierDocument)){
            var file=JsonSerializer.Deserialize<WebSupplierDocument>(intent.Body,WebOperationFields.Json)!;
            if(file.Kind is not("business-license" or "tax-registration" or "production-license" or "inspection-report"))throw new WebWorkspaceException(HttpStatusCode.BadRequest,"证照类型无效。");
            return await receipts.Dispatch(intent,action,()=>client.SupplierDocumentAsync(scope.Store.ShopId,Path(action.Path,intent.Id,intent.Filters),file));
        }
        return await receipts.Dispatch(intent,action,()=>client.OperationAsync(scope.Store.ShopId,Path(action.Path,intent.Id,intent.Filters),new HttpMethod(action.Method),action.Body is null?null:JsonNode.Parse(intent.Body),intent.RequestKey));
    }
    private string Seal(WebOperationIntent intent)=>protector.Protect(JsonSerializer.Serialize(intent,ProtectedIntentJson));
    public static WebOperationField[] Schema(WebOperationAction action,WebOperationScope? scope=null){
        WebOperationField Guard(WebOperationField field)=>field with{Hidden=field.Hidden||field.Name=="overridePrice"&&scope is not null&&scope.Role!="Owner"&&scope.PosPermissions?.Contains("pos.price_override",StringComparer.Ordinal)!=true,Children=field.Children.Select(Guard).ToArray(),Item=field.Item is null?null:Guard(field.Item)};
        return action.Body is null?[]:WebOperationFields.Schema(action.Body).Select(f=>f.Name=="dryRun"||
            action.Body==typeof(eShop.Shop.API.ShopVoucherDraft)&&f.Name=="documents"||
            action.Fields is not null&&!action.Fields.Contains(f.Name,StringComparer.OrdinalIgnoreCase)?f with{Hidden=true}:Guard(f)).ToArray();
    }
    private WebOperationIntent ReadToken(string token){
        try{if(string.IsNullOrWhiteSpace(token)||token.Length>24*1024*1024)throw new CryptographicException();var intent=JsonSerializer.Deserialize<WebOperationIntent>(protector.Unprotect(token))??throw new CryptographicException();if(token.Length>12*1024*1024&&intent.Module!="vouchers")throw new CryptographicException();return intent;}
        catch(Exception e)when(e is CryptographicException or JsonException or FormatException){throw new WebWorkspaceException(HttpStatusCode.BadRequest,"页面凭据无效，请重新打开业务表单。");}
    }
    public static string Path(string template,string? id,IReadOnlyDictionary<string,string> filters)=>Regex.Replace(template,"\\{([a-zA-Z]+)\\}",match=>{
        var name=match.Groups[1].Value;var value=name=="id"?id:filters.GetValueOrDefault(name);
        if(string.IsNullOrWhiteSpace(value)||value.Length>100||!Regex.IsMatch(value,"^[\\p{L}\\p{N}_-]+$"))throw new WebWorkspaceException(HttpStatusCode.BadRequest,"请先填写“"+WebOperationText.Label(name)+"”后查询。");return Uri.EscapeDataString(value);
    });
    private static Dictionary<string,string> Filters(WebOperationView view,IQueryCollection query){
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var key in view.Filters??[]){var value=query[key].ToString().Trim();if(value.Length>120)throw new WebWorkspaceException(HttpStatusCode.BadRequest,"筛选内容过长。");if(value.Length>0||key=="query")values[key]=value;}
        var now=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        if((view.Filters??[]).Contains("asOf")&&!values.ContainsKey("asOf"))values["asOf"]=now.ToString("yyyy-MM-dd");
        if(view.Path=="api/shop/accounting/ledger"){if(!values.ContainsKey("from"))values["from"]=now.ToString("yyyy-MM-01");if(!values.ContainsKey("to"))values["to"]=now.ToString("yyyy-MM-dd");}
        foreach(var key in new[]{"year","month","day"})if(!values.ContainsKey(key))values[key]=key=="year"?now.Year.ToString(CultureInfo.InvariantCulture):key=="month"?now.Month.ToString(CultureInfo.InvariantCulture):now.ToString("yyyy-MM-dd");
        if(!int.TryParse(values["year"],out var year)||year is <1 or >9999||!int.TryParse(values["month"],out var month)||month is <1 or >12)throw new WebWorkspaceException(HttpStatusCode.BadRequest,"请填写有效的会计年月。");
        values["period"]=$"{year:D4}-{month:D2}";
        values["pageIndex"]=int.TryParse(query["page"],out var page)?Math.Clamp(page,0,100000).ToString(CultureInfo.InvariantCulture):"0";values["page"]=values["pageIndex"];values["pageSize"]="20";return values;
    }
    private static string WithQuery(string path,IReadOnlyDictionary<string,string> filters){
        var timestamp=path.StartsWith("api/shop/orders",StringComparison.Ordinal)||path.StartsWith("api/shop/inventory/ledger",StringComparison.Ordinal)||path.StartsWith("api/shop/funds/",StringComparison.Ordinal)||path.StartsWith("api/shop/reports/",StringComparison.Ordinal)||path.StartsWith("api/shop/pos/loss/log",StringComparison.Ordinal);
        string Value(KeyValuePair<string,string> pair){
            if(timestamp&&pair.Key is "from" or "to"&&DateOnly.TryParseExact(pair.Value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)){
                var time=pair.Key=="to"?new TimeOnly(23,59,59,999):TimeOnly.MinValue;
                return new DateTimeOffset(date.ToDateTime(time),TimeSpan.FromHours(8)).ToString("O",CultureInfo.InvariantCulture);
            }return pair.Value;
        }
        return path+(path.Contains('?')?"&":"?")+string.Join("&",filters.Select(x=>Uri.EscapeDataString(x.Key)+"="+Uri.EscapeDataString(Value(x))));
    }
}
