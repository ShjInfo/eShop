using System.Text.Json.Serialization;

namespace eShop.ClientApp.Models.Shops;

public sealed record PlatformActivityPage(List<PlatformActivityRow> Items,int TotalCount,int Page,int PageSize);
public sealed record PlatformActivityRow(int Id,int ActivityLogTypeId,string SystemKeyword,string ActivityName,
    string PersonId,string ActorName,string Comment,DateTime CreatedOnUtc,Guid OperationId,
    string UserId,string UserName,Guid? PersonGuid,bool? OldActive,bool? NewActive,string Reason)
{
    [JsonIgnore] public string CreatedAtText=>CreatedOnUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    [JsonIgnore] public string ActorText=>string.IsNullOrWhiteSpace(ActorName)?PersonId:ActorName;
    [JsonIgnore] public string TargetText=>string.IsNullOrWhiteSpace(UserName)?UserId??"—":UserName;
    [JsonIgnore] public string StateChangeText=>OldActive.HasValue&&NewActive.HasValue
        ?$"{(OldActive.Value?"启用":"停用")} → {(NewActive.Value?"启用":"停用")}":"—";
    // 是否真的发生了状态变更。多数活动记录并不涉及启停，界面据此决定是否显示变更标识，
    // 避免出现一整列的「状态变更：—」。
    [JsonIgnore] public bool HasStateChange=>OldActive.HasValue&&NewActive.HasValue;
    // 变更方向的稳定标识，供界面按语义着色（DataTrigger 走字符串比较最可靠）。
    // 与 StateChangeText 的显示文案解耦：改中文措辞不会连带改坏配色。
    [JsonIgnore] public string StateChangeKey=>NewActive switch{true=>"Activated",false=>"Deactivated",_=>"None"};
    [JsonIgnore] public IReadOnlyList<CustomerDetailPill> Details=>[
        new("日志编号",Id.ToString()),new("类型编号",ActivityLogTypeId.ToString()),new("活动关键字",SystemKeyword),
        new("操作人账号 ID",PersonId),new("客户账号 ID",UserId??"—"),new("客户人员标识",PersonGuid?.ToString()??"—"),
        new("操作编号",OperationId.ToString()),new("原状态",OldActive.HasValue?(OldActive.Value?"启用":"停用"):"—"),
        new("新状态",NewActive.HasValue?(NewActive.Value?"启用":"停用"):"—")];
}
