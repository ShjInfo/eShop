#nullable enable
namespace eShop.ClientApp.Models.Shops;

public sealed record SubmitShopApplicationRequest(Guid Id, string Name, string ContactName, string Phone, string Description, int? CategoryId = null, string Location = "", double? Latitude = null, double? Longitude = null, string HostingMode = "platform", string? AgreementVersion = null, ShopApplicationImage? Logo = null, ShopApplicationImage? BusinessLicense = null, ShopApplicationImage? Storefront = null, ShopAgreementSigning? AgreementSigning = null, long? DraftRevision = null, string? ExternalUrl = null);
public sealed record ReviewShopApplicationRequest(RegisterShopRequest? Shop, string? Note);
public sealed record ShopApplicationSummary(Guid Id, string ApplicantSubject, string Name, string ContactName, string Phone,
    string Description, byte Status, string? ReviewNote, Guid? OwnerGlobalPersonId, int? ShopId,
    DateTime CreatedOnUtc, DateTime? ReviewedOnUtc, byte? DatabaseProvisioningStatus, string? DatabaseName, int? CategoryId = null, string Location = "", double? Latitude = null, double? Longitude = null, string HostingMode = "platform", string? AgreementVersion = null, string? CategoryName = null, bool HasLogo = false, bool HasBusinessLicense = false, bool HasStorefront = false, bool HasAgreementSigning = false, string? AgreementSignerName = null, DateTime? AgreementSignedOnUtc = null, bool HasAgreementSignature = false, bool HasSignedAgreementFile = false, string? ExternalUrl = null)
{
    public eShop.SelfHosting.DeploymentStatus? Deployment {get;init;}
    public string? ApplicantUserName { get; init; }
    public string ApplicantDisplayName => string.IsNullOrWhiteSpace(ApplicantUserName) ? ApplicantSubject : ApplicantUserName;
    public string AgreementSigningText => HasAgreementSigning ? $"签署人：{AgreementSignerName}；留档时间：{(AgreementSignedOnUtc.HasValue ? DateTime.SpecifyKind(AgreementSignedOnUtc.Value,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "未记录")}；协议版本：{AgreementVersion}" : "未提供协议签署资料";
    public string DetailsText => $"开店种类：{CategoryName ?? CategoryId?.ToString() ?? "未选择"}\n承载方式：{(HostingMode == "self" ? "自有主机" : "平台服务器")}\n位置：{Location}\n坐标（WGS84）：{Latitude?.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)}, {Longitude?.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)}\n对外访问线路（仅留档，平台使用自身代理线路）：{(string.IsNullOrWhiteSpace(ExternalUrl)?"未提供":ExternalUrl)}\n协议版本：{AgreementVersion ?? "未记录（历史申请）"}";
    public bool HasRegisteredShop=>ShopId.HasValue;
    public bool CanCheckHostedService=>Status==2&&HostingMode!="self"&&ShopId.HasValue&&DatabaseProvisioningStatus==2;
    public bool CanDownloadInstallation=>Status==2&&HostingMode=="self"&&ShopId.HasValue;
    public string StatusText => Status == 2 && HostingMode == "self" ? Deployment?.StatusText??"审核通过，请下载安装包在本机安装" : Status switch
    {
        0 => "待平台审核",
        1 => "审核通过，店主授权待完成",
        2 => DatabaseProvisioningStatus switch
        {
            0 => "审核通过，等待初始化",
            1 => "审核通过，数据库初始化中",
            2 when !string.IsNullOrWhiteSpace(DatabaseName) => "店铺已开通，重新打开应用即可同步管理权限",
            3 => "审核通过，初始化失败，平台可重试",
            _ => "审核通过，等待平台确认初始化结果"
        },
        3 => "申请未通过",
        _ => "未知状态，请联系平台管理员"
    };
    public string DisplayName => $"{Name} · {ContactName} · {StatusText}";
    public string SubmittedAtText => DateTime.SpecifyKind(CreatedOnUtc, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string ReviewText => string.IsNullOrWhiteSpace(ReviewNote) ? "暂无审核说明" : ReviewNote;
    public bool CanContinue => Status == 2 && ShopId.HasValue && HostingMode != "self";
}

public sealed record ApplicationCategoryOption(int Id, string Name);
public sealed record ShopApplicationOptions(List<ApplicationCategoryOption> Categories, string AgreementVersion, string AgreementName);
public sealed record UploadShopAgreementRequest(string FileName, byte[] Content);

public sealed record ShopApplicationImage(string FileName, byte[] Content);

public sealed record ShopApplicationFile(string FileName, byte[] Content, string ContentType);
public sealed record ShopAgreementSigning(string SignerName, bool Confirmed, byte[]? SignaturePng = null, ShopApplicationFile? SignedFile = null);
