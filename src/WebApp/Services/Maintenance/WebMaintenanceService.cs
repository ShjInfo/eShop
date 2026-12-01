using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Operations;
using eShop.WebApp.Services.Workspace;
using Microsoft.AspNetCore.DataProtection;

namespace eShop.WebApp.Services.Maintenance;
public sealed record WebMaintenanceScope(string Subject,Guid Actor,bool Admin,bool Captain){public string Role=>Admin?"PlatformAdmin":"Captain";}
public sealed record WebMaintenancePage(WebMaintenanceScope Scope,WebMaintenanceModule Module,WebOperationView View,Dictionary<string,string> Filters,JsonNode? Data,string? Id,JsonObject? District,JsonObject? Snapshot);
public sealed class WebMaintenanceService(WebWorkspaceContext workspace,WebStoreContext account,WebStoreClient client,IHttpContextAccessor http,IDataProtectionProvider protection,WebOperationReceipts receipts)
{
    private readonly IDataProtector protector=protection.CreateProtector("eShop.WebApp.MaintenanceIntent.v1");
    public async Task<WebMaintenanceScope> Scope(string module){
        var definition=WebMaintenanceCatalog.Module(module);var state=await workspace.GetAsync();var verified=http.HttpContext?.Items[WebSessionEvents.AccountKey] as WebAccount;
        if(verified is null)throw new WebWorkspaceException(HttpStatusCode.Unauthorized,"请重新登录。");
        if(state.MaintenanceError is not null)throw new WebWorkspaceException(HttpStatusCode.ServiceUnavailable,state.MaintenanceError);
        if(!state.CanMaintain||definition.AdminOnly&&!state.IsPlatformAdmin
            ||definition.District&&!state.IsCommunityCaptain&&!state.IsPlatformAdmin)
            throw new WebWorkspaceException(HttpStatusCode.Forbidden,"当前账号没有此维护权限。");
        return new(account.Account().Subject,verified.PersonGuid,state.IsPlatformAdmin,state.IsCommunityCaptain);
    }
    public static bool Allowed(WebMaintenanceScope scope,WebOperationAction action,string view)=>(action.Roles is null||action.Roles.Contains(scope.Role,StringComparer.Ordinal)||scope.Captain&&action.Roles.Contains("Captain",StringComparer.Ordinal))&&(action.Views is null||action.Views.Contains(view,StringComparer.Ordinal))&&(!(action.Body==typeof(eShop.Community.CommunityCommand)&&action.Key is "propose" or "file" or "withdraw-decision" or "execute")||scope.Captain);
    public static JsonArray? Rows(JsonNode? data)=>data as JsonArray??(data as JsonObject)?["items"] as JsonArray??(data as JsonObject)?["data"] as JsonArray??(data as JsonObject)?["users"] as JsonArray;
    public async Task<WebMaintenancePage> Read(string module,string? view,string? id,IQueryCollection query){
        var definition=WebMaintenanceCatalog.Module(module);var scope=await Scope(module);var selected=definition.Views.FirstOrDefault(v=>v.Key==view)??definition.Views[0];var filters=new Dictionary<string,string>();
        foreach(var field in selected.Filters??[]){var value=query[field].ToString().Trim();if(value.Length>120)throw new WebWorkspaceException(HttpStatusCode.BadRequest,"筛选条件过长。");if(value.Length>0)filters[field]=value;}
        var page=int.TryParse(query["page"],out var number)?Math.Clamp(number,1,100000):1;filters["page"]=page.ToString(CultureInfo.InvariantCulture);filters["pageIndex"]=(page-1).ToString(CultureInfo.InvariantCulture);filters["pageSize"]="20";
        if(definition.District&&query["districtId"].ToString() is {Length:>0} districtFilter)filters["districtId"]=districtFilter;
        JsonNode? data=null;JsonObject? district=null,snapshot=null;
        if(definition.District){
            snapshot=(await client.MaintenanceAsync("api/community-captains")) as JsonObject??throw new WebWorkspaceException(HttpStatusCode.ServiceUnavailable,"辖区资料暂不可用。");
            var districts=snapshot["districts"] as JsonArray??[];
            if(selected.Key=="meetings")data=snapshot["meetings"]?.DeepClone();
            else{
                if(!filters.ContainsKey("districtId")&&districts.Count==1)filters["districtId"]=districts[0]!["id"]!.ToString();
                if(filters.TryGetValue("districtId",out var districtId)){
                    district=districts.OfType<JsonObject>().SingleOrDefault(d=>d["id"]?.ToString()==districtId)?.DeepClone().AsObject()??throw new WebWorkspaceException(HttpStatusCode.Forbidden,"该小区不在当前维护范围内。");
                    data=selected.DataField is null?district.DeepClone():WebOperationFields.Find(district,selected.DataField)?.DeepClone();
                    if(selected.DataField is "shops" or "customers"){
                        var keys=(data as JsonArray??[]).Select(x=>x?.ToString()).ToHashSet();var source=snapshot[selected.DataField=="shops"?"shops":"people"] as JsonArray??[];
                        data=new JsonArray(source.OfType<JsonObject>().Where(x=>keys.Contains(x["id"]?.ToString())).Select(x=>x.DeepClone()).ToArray());
                    }
                }
            }
        }else if((selected.Filters??[]).Any(f=>selected.Path.Contains("{"+f+"}",StringComparison.Ordinal)&&!filters.ContainsKey(f)))data=null;
        else{
            data=await client.MaintenanceAsync(Query(WebOperationService.Path(id is not null&&selected.Detail is not null?selected.Detail:selected.Path,id,filters),filters));
            if(selected.DataField is not null){snapshot=data as JsonObject;data=WebOperationFields.Find(data,selected.DataField)?.DeepClone();}
        }
        if(definition.Kinds is not null&&data is JsonArray kindRows)data=new JsonArray(kindRows.Where(row=>definition.Kinds.Contains(row?["kind"]?.ToString(),StringComparer.Ordinal)).Select(row=>row?.DeepClone()).ToArray());
        if(!string.IsNullOrWhiteSpace(id)&&selected.Detail is null){
            data=Rows(data)?.OfType<JsonObject>().FirstOrDefault(row=>WebOperationFields.Find(row,selected.IdField)?.ToString()==id)?.DeepClone()??throw new WebWorkspaceException(HttpStatusCode.NotFound,"记录不存在、已变化或不在当前查询范围内。");
        }
        if(module=="districts"&&id is not null&&data is JsonObject selectedDistrict){district=selectedDistrict;filters["districtId"]=id;}
        if(module=="community-meetings"&&id is not null&&data is JsonObject meeting){filters["districtId"]=meeting["districtId"]!.ToString();district=new JsonObject{["id"]=meeting["districtId"]?.DeepClone(),["name"]=meeting["districtName"]?.DeepClone(),["version"]=meeting["version"]?.DeepClone()};}
        if(id is null&&data is JsonArray all){
            var term=filters.GetValueOrDefault("search");var rows=all.Where(x=>string.IsNullOrWhiteSpace(term)||x?.ToJsonString().Contains(term,StringComparison.OrdinalIgnoreCase)==true).ToArray();
            data=new JsonObject{["items"]=new JsonArray(rows.Skip((page-1)*20).Take(20).Select(x=>x?.DeepClone()).ToArray()),["total"]=rows.Length,["page"]=page,["pageSize"]=20,["hasMore"]=rows.Length>page*20};
        }
        return new(scope,definition,selected,filters,data,string.IsNullOrWhiteSpace(id)?null:id,district,snapshot);
    }
    public async Task<string> EditToken(WebMaintenancePage page,WebOperationAction action){
        if(!Allowed(page.Scope,action,page.View.Key)||action.Selected&&page.Id is null)throw new WebWorkspaceException(HttpStatusCode.Forbidden,"请先打开有权办理的记录。");
        var source=action.BodySource is not null?await client.MaintenanceAsync(Query(WebOperationService.Path(action.BodySource,page.Id,page.Filters),page.Filters)):page.Data;
        var baseline=action.Body is null?new JsonObject():WebOperationFields.New(action.Body,action.Selected||action.BodySource is not null?source:null);
        if(action.Body==typeof(eShop.Community.CommunityCommand)){
            baseline["action"]=action.Key;baseline["version"]=page.District?["version"]?.DeepClone()??0;
            if(action.Key=="configure")baseline["personId"]=page.District?["captainId"]?.DeepClone();
            if(action.Key=="propose")baseline["personId"]=(source as JsonObject)?["customerId"]?.DeepClone();
            if(action.Key=="create-work")baseline["kind"]=page.Module.Kinds?.FirstOrDefault()??"事务";
            if(action.Selected&&page.Module.Key!="districts")baseline["itemId"]=page.Id;
            if(action.Key=="office")baseline["office"]=page.District?["office"]?.DeepClone();
            if(action.Key=="center")baseline["center"]=page.District?["center"]?.DeepClone()??new JsonObject();
        }
        if(action.Body==typeof(WebShopStatus))baseline["expectedRevision"]=(source as JsonObject)?["statusRevision"]?.DeepClone();
        if(action.Body==typeof(WebCustomerStatus)){baseline["expectedActive"]=(source as JsonObject)?["active"]?.DeepClone();baseline["operationId"]=Guid.NewGuid();}
        if(action.Body==typeof(WebCustomerRoles)){baseline["expectedRoles"]=(source as JsonObject)?["roles"]?.DeepClone();if((source as JsonObject)?["readOnly"]?.ToString()=="true")throw new WebWorkspaceException(HttpStatusCode.Forbidden,"该账号角色受保护，不能在此修改。");}
        if(action.Body==typeof(eShop.Platform.Finance.FinancialAdvisorRegistration))baseline["active"]=true;
        if(action.Body==typeof(WebApplicationNotice)){
            var issues=await client.MaintenanceAsync($"api/platform/shop-applications/{page.Id}/review-issues");
            if(issues?["sentMessageId"] is not null)throw new WebWorkspaceException(HttpStatusCode.Conflict,"本次申请已经发送过审核汇总，请查看申请往来私信。");
            baseline["applicationId"]=page.Id;baseline["recipientUserName"]=(source as JsonObject)?["applicantUserName"]?.DeepClone()??"申请人";baseline["subject"]="店铺申请审核问题";baseline["text"]=string.Join("\n\n",(issues?["locationIssues"] as JsonArray??[]).Select(x=>x?.ToString()));
        }
        if(action.Body==typeof(WebApplicationLocation)){var original=source as JsonObject;baseline["id"]=Guid.NewGuid();foreach(var name in new[]{"location","latitude","longitude"})baseline["expected"+char.ToUpperInvariant(name[0])+name[1..]]=original?[name]?.DeepClone();}
        if(action.Body==typeof(WebReviewShop)&&action.Key=="approve"&&source is JsonObject application){
            if(application["status"]?.ToString()=="1")baseline["shop"]=null;
            else{var shop=WebOperationFields.New(typeof(WebRegisterShop));shop["name"]=application["name"]?.DeepClone();shop["ownerGlobalPersonId"]=Guid.Empty;shop["shopCategoryId"]=application["categoryId"]?.DeepClone()??0;baseline["shop"]=shop;}
        }
        return Seal(new(page.Scope.Subject,0,"maintenance/"+page.Module.Key,page.View.Key,action.Key,page.Id,page.Filters,baseline.ToJsonString(),Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.AddMinutes(20),"edit"));
    }
    public WebOperationIntent Inspect(string token){try{return JsonSerializer.Deserialize<WebOperationIntent>(protector.Unprotect(token))??throw new CryptographicException();}catch(Exception e)when(e is CryptographicException or JsonException or FormatException){throw new WebWorkspaceException(HttpStatusCode.BadRequest,"页面凭据无效，请重新打开维护表单。");}}
    public async Task<(WebOperationIntent Intent,WebMaintenanceScope Scope,WebOperationAction Action)> Validate(string token,string module,string phase){
        if(string.IsNullOrWhiteSpace(token)||token.Length>12*1024*1024)throw new WebWorkspaceException(HttpStatusCode.BadRequest,"页面凭据无效。");
        var intent=Inspect(token);var scope=await Scope(module);var action=WebMaintenanceCatalog.Module(module).Actions.SingleOrDefault(a=>a.Key==intent.Action);
        if(intent.Module!="maintenance/"+module||intent.Subject!=scope.Subject||intent.Phase!=phase||intent.Expires<DateTimeOffset.UtcNow||action is null||!Allowed(scope,action,intent.View))throw new WebWorkspaceException(HttpStatusCode.Forbidden,"账号、权限或页面已变化，请重新打开维护记录。");
        return(intent,scope,action);
    }
    public static WebOperationField[] Schema(WebOperationAction action){
        WebOperationField Adjust(WebOperationField field)=>field with{
            Hidden=action.Body==typeof(WebShopCategory)&&field.Name=="published"?false:field.Hidden||action.Body==typeof(WebReviewShop)&&field.Name=="ownerGlobalPersonId",
            Title=action.Key=="attach"&&field.Name=="data"?"证据文件":field.Title,
            Children=field.Children.Select(Adjust).ToArray(),Item=field.Item is null?null:Adjust(field.Item)};
        return WebOperationService.Schema(action).Select(Adjust).ToArray();
    }
    public async Task<string> Review(string token,string module,IFormCollection form){
        var (intent,_,action)=await Validate(token,module,"edit");var body=action.Body is null?new JsonObject():WebOperationFields.Bind(Schema(action),JsonNode.Parse(intent.Body)!.AsObject(),form);
        if(action.Body is not null){var typed=JsonSerializer.Deserialize(body.ToJsonString(),action.Body,WebOperationFields.Json)??throw new FormatException("维护表单不完整。");body=JsonSerializer.SerializeToNode(typed,action.Body,WebOperationFields.Json)!.AsObject();}
        return Seal(intent with{Body=body.ToJsonString(),Phase="review"});
    }
    public async Task<JsonNode?> Execute(string token,string module){
        var (intent,_,action)=await Validate(token,module,"review");JsonNode? sensitive=null;
        var result=await receipts.Dispatch(intent,action,async()=>{
            var reply=await client.MaintenanceAsync(WebOperationService.Path(action.Path,intent.Id,intent.Filters),new(action.Method),action.Body is null?null:JsonNode.Parse(intent.Body),intent.RequestKey);
            if(action.Body==typeof(WebCustomerReset)){sensitive=reply;return new JsonObject{["message"]="密码重设凭据已签发。此回执不重复显示凭据，请勿重复签发。"};}return reply;
        });return sensitive??result;
    }
    private string Seal(WebOperationIntent intent)=>protector.Protect(JsonSerializer.Serialize(intent));
    private static string Query(string path,IReadOnlyDictionary<string,string> filters)=>path+(path.Contains('?')?"&":"?")+string.Join("&",filters.Select(p=>Uri.EscapeDataString(p.Key)+"="+Uri.EscapeDataString(p.Value)));
}
