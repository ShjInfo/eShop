using System.Text.Json.Nodes;
using eShop.WebApp.Services.Commerce;
using eShop.WebApp.Services.Operations;
using eShop.WebApp.Services.Workspace;
namespace eShop.WebApp.Services.Maintenance;
public static class WebMaintenanceLookups
{
    public static async Task<IReadOnlyDictionary<string,WebOperationOption[]>> Load(WebMaintenancePage page,WebOperationAction action,WebStoreClient client){
        var result=new Dictionary<string,WebOperationOption[]>(StringComparer.OrdinalIgnoreCase);
        void Add(string field,JsonNode? data,string id="id",string name="name"){
            var rows=WebMaintenanceService.Rows(data);if(rows is null)return;
            result[field]=rows.OfType<JsonObject>().Where(x=>x[id] is not null).Select(x=>new WebOperationOption(x[id]!.ToString(),(x[name]?.ToString()??x[id]!.ToString())+" · "+x[id])).ToArray();
        }
        if(page.Snapshot is not null){
            var people=page.Snapshot["people"]?.DeepClone();var shops=page.Snapshot["shops"]?.DeepClone();
            if(page.Module.District&&page.District is not null){
                JsonNode? Restricted(JsonNode? source,string field){var ids=(page.District[field] as JsonArray??[]).Select(x=>x?.ToString()).ToHashSet();return new JsonArray((source as JsonArray??[]).Where(x=>ids.Contains(x?["id"]?.ToString())).Select(x=>x?.DeepClone()).ToArray());}
                people=Restricted(people,"customers");shops=Restricted(shops,"shops");
            }
            Add("personId",people);Add("shopId",shops);
        }
        if(page.Module.Key is "registration" or "applications"){
            try{var options=await client.MaintenanceAsync("api/platform/shop-applications/review-options");Add("ownerGlobalPersonId",options?["owners"],"personGuid");Add("shopCategoryId",options?["categories"]);Add("storageId",options?["storages"]);Add("addressId",options?["addresses"]);}catch(WebWorkspaceException){ }
            if(page.Module.Key=="registration")try{Add("ownerGlobalPersonId",await client.MaintenanceAsync("api/platform/customers?page=1&pageSize=100"),"personGuid","username");}catch(WebWorkspaceException){ }
        }
        if(page.Module.Key=="customer-roles"&&page.Data?["options"] is JsonArray roles)result["roles"]=roles.Select(x=>new WebOperationOption(x!.ToString(),x!.ToString())).ToArray();
        if(action.Body==typeof(eShop.Community.CommunityCommand)){
            (string,string)[] choices=action.Key switch{
                "create-work"=>new[]{"事务","咨询","需求","巡查","整改","投诉","履职报告","交接","申诉"}.Select(x=>(x,x)).ToArray(),
                "notice"=>[("通知","通知"),("活动","活动")],
                "propose"=>new[]{"停店","恢复营业","封号","解封","处罚","退款裁定"}.Select(x=>(x,x)).ToArray(),_=>[]};
            result["kind"]=choices.Select(x=>new WebOperationOption(x.Item1,x.Item2)).ToArray();
            if(action.Key=="create-work"&&page.Module.Kinds is {} kinds)result["kind"]=kinds.Select(x=>new WebOperationOption(x,x)).ToArray();
            result["state"]=new[]{"待受理","办理中","待反馈","待协作","已办结","已撤销"}.Select(x=>new WebOperationOption(x,x)).ToArray();
        }
        if(action.Body==typeof(WebRuleReview))result["decision"]=[new("Publish","发布"),new("Reject","拒绝"),new("Withdraw","撤回")];
        return result;
    }
}
