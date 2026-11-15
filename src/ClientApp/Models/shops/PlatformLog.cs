using System.Text.Json.Serialization;

namespace eShop.ClientApp.Models.Shops;

public sealed record PlatformLogPage(List<PlatformLogRow> Items,int TotalCount,int Page,int PageSize);
public sealed record PlatformLogRow(int Id,int LogLevelId,string ShortMessage,string FullMessage,
    string IpAddress,string PersonId,string UserName,string PageUrl,string ReferrerUrl,DateTime CreatedOnUtc)
{
    [JsonIgnore] public string CreatedAtText=>CreatedOnUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    [JsonIgnore] public string UserText=>UserName??PersonId??"—";
    [JsonIgnore] public string LevelText=>LogLevelId switch{10=>"调试",20=>"信息",30=>"警告",40=>"错误",50=>"严重",_=>$"未知（{LogLevelId}）"};
    // 级别的稳定标识，供界面按语义着色（DataTrigger 走字符串比较最可靠）。
    // 与 LevelText 的显示文案解耦：改中文措辞不会连带改坏配色。
    [JsonIgnore] public string LevelKey=>LogLevelId switch{10=>"Debug",20=>"Info",30=>"Warn",40=>"Error",50=>"Fatal",_=>"Unknown"};
    [JsonIgnore] public IReadOnlyList<CustomerDetailPill> Details=>[
        new("日志编号",Id.ToString()),new("级别编号",LogLevelId.ToString()),new("关联账号 ID",PersonId??"—"),
        new("IP 地址",IpAddress??"—"),new("页面地址",PageUrl??"—"),new("来源页面",ReferrerUrl??"—")];
}
