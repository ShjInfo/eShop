#nullable enable
namespace eShop.ClientApp.Models.Shops;

public sealed record ManagedShop
{
    public eShop.SelfHosting.DeploymentStatus? Deployment {get;init;}
    public bool IsDisabled { get; init; }
    public string? DisabledReason { get; init; }
    public long StatusRevision { get; init; }
    public DateTime? StatusChangedOnUtc { get; init; }
    public Guid? ApplicationId { get; init; }
    public string? ApplicantSubject { get; init; }
    public byte? ApplicationStatus { get; init; }
    public string? HostingMode { get; init; }
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public int OwnerId { get; init; }
    public string OwnerName { get; init; } = "";
    public int ShopCategoryId { get; init; }
    public string CategoryName { get; init; } = "";
    public Guid? CommunityDistrictId { get; init; }
    public string? CommunityDistrictName { get; init; }
    public string CommunityDistrictText=>CommunityDistrictId.HasValue?CommunityDistrictName??"小区名称未填写":"未分配小区";
    public int AddressId { get; init; }
    public string Address { get; init; } = "";
    public int State { get; init; }
    public byte DatabaseProvisioningStatus { get; init; }
    public string? DatabaseName { get; init; }
    public string Url { get; init; } = "";
    public bool SslEnabled { get; init; }
    public string? SecureUrl { get; init; }
    public string? ShortDescription { get; init; }
    public string? FullDescription { get; init; }
    public bool CanInitialize=>!IsDisabled&&Id>0&&(State&1)!=0&&HostingMode!="self"
        &&(ApplicationStatus is null or 2)&&DatabaseProvisioningStatus is 0 or 3;
    public bool CanReview=>ApplicationId.HasValue&&ApplicationStatus is 0 or 1;
    public bool CanViewInitialization=>!IsDisabled&&Id>0&&(State&1)!=0&&HostingMode!="self"
        &&(ApplicationStatus is null or 2)&&DatabaseProvisioningStatus==1;
    public string PrimaryActionText=>CanReview?(ApplicationStatus==1?"继续授权":"审核")
        :CanInitialize?(DatabaseProvisioningStatus==3?"重试初始化":"初始化")
        :CanViewInitialization?"查看进度":"";
    public bool HasPrimaryAction=>PrimaryActionText.Length>0;
    public bool ShowStatusLabel=>!CanInitialize;
    public string StatusText => IsDisabled ? "已停用" : ApplicationStatus switch
    {
        0 => "申请中，待审核",
        1 => "审核通过，授权待完成",
        3 => "申请未通过",
        2 when HostingMode == "self" => Deployment?.StatusText??"待店主下载安装包",
        2 when Id <= 0 => "审核通过，待确认开店结果",
        _ => RegisteredStatusText
    };
    private string RegisteredStatusText => (State & 1) == 0 ? "未注册" : DatabaseProvisioningStatus switch
    {
        0 => "待初始化店铺装修包（点击继续）",
        1 => "初始化中",
        2 when !string.IsNullOrWhiteSpace(DatabaseName) => "店铺可用",
        2 => "初始化结果不完整",
        3 => "初始化失败（点击重试）",
        _ => "未知状态"
    };
}

public sealed record ChangeShopStatusRequest(bool IsDisabled, string? Reason, long ExpectedRevision);
public sealed record ShopDistrictOption(Guid Id,string Name,bool Active);
public sealed record ShopDistrictFilter(Guid? Id,string Name,bool Unassigned=false);
