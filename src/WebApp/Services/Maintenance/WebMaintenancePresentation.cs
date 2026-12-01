using System.Text.Json.Nodes;
using eShop.WebApp.Services.Operations;
namespace eShop.WebApp.Services.Maintenance;
public static class WebMaintenancePresentation
{
    public static JsonNode? Display(JsonNode? source,string module){
        if(source is JsonArray rows)return new JsonArray(rows.Select(row=>Display(row,module)).ToArray());
        if(source is not JsonObject obj)return source?.DeepClone();
        var data=new JsonObject(obj.Select(pair=>KeyValuePair.Create(pair.Key,Display(pair.Value,module))));
        if(module=="shops"&&data["isDisabled"] is {} disabled){data["platformOperationState"]=disabled.ToString()=="true"?"平台已停止运营":"正常运营";data.Remove("isDisabled");}
        if(data["databaseProvisioningStatus"] is {} provisioning)data["initializationState"]=provisioning.ToString() switch{"0"=>"尚未初始化","1"=>"初始化中","2"=>"已就绪","3"=>"初始化失败",_=>"请核对后端状态"};
        if(module=="applications"&&data["status"] is {} status)data["applicationState"]=status.ToString() switch{"0"=>"待审核","1"=>"待完成店主授权","2"=>"审核与授权已完成","3"=>"已拒绝",_=>"请核对后端状态"};
        if(data["logLevelId"] is {} level)data["levelCaption"]=level.ToString() switch{"10"=>"调试","20"=>"信息","30"=>"警告","40"=>"错误","50"=>"严重",_=>level.ToString()};
        var priority=new[]{"name","username","ownerName","platformOperationState","applicationState","initializationState","isDisabled","communityDistrictName","hostingMode","levelCaption","shortMessage","activityName","actorName","reason","createdOnUtc"};
        return new JsonObject(data.OrderBy(pair=>Array.IndexOf(priority,pair.Key) is var index&&index>=0?index:priority.Length).Select(pair=>KeyValuePair.Create(pair.Key,pair.Value?.DeepClone())));
    }
}
