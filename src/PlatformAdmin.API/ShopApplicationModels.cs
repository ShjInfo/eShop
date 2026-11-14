namespace eShop.PlatformAdmin.API;

public sealed record SubmitShopApplicationRequest(Guid Id, string Name, string ContactName, string Phone, string Description, int? CategoryId = null, string Location = "", double? Latitude = null, double? Longitude = null, string HostingMode = "platform", string? AgreementVersion = null, ShopApplicationImage? Logo = null, ShopApplicationImage? BusinessLicense = null, ShopApplicationImage? Storefront = null, ShopAgreementSigning? AgreementSigning = null, long? DraftRevision = null, string? ExternalUrl = null);
public sealed record ReviewShopApplicationRequest(RegisterShopRequest? Shop, string? Note);
public sealed record ShopApplicationSummary(Guid Id, string ApplicantSubject, string Name, string ContactName, string Phone,
    string Description, byte Status, string? ReviewNote, Guid? OwnerGlobalPersonId, int? ShopId,
    DateTime CreatedOnUtc, DateTime? ReviewedOnUtc, byte? DatabaseProvisioningStatus, string? DatabaseName, int? CategoryId = null, string Location = "", double? Latitude = null, double? Longitude = null, string HostingMode = "platform", string? AgreementVersion = null, string? CategoryName = null, bool HasLogo = false, bool HasBusinessLicense = false, bool HasStorefront = false, bool HasAgreementSigning = false, string? AgreementSignerName = null, DateTime? AgreementSignedOnUtc = null, bool HasAgreementSignature = false, bool HasSignedAgreementFile = false, string? ExternalUrl = null)
{
    public eShop.SelfHosting.DeploymentStatus? Deployment {get;init;}
    public string? ApplicantUserName { get; init; }
}

public static class ShopApplicationValidation
{
    internal static bool HasValidCoordinates(double? latitude, double? longitude) =>
        latitude is double lat && longitude is double lng && double.IsFinite(lat) && double.IsFinite(lng)
        && Math.Abs(lat) <= 90 && Math.Abs(lng) <= 180 && (lat != 0 || lng != 0);

    internal static void RequireCoordinates(double? latitude, double? longitude)
    {
        if (!HasValidCoordinates(latitude, longitude))
            throw new ShopRegistrationException("请在地图上选择有效的店铺位置，不能使用 (0,0)。", 400);
    }

    public static void Validate(SubmitShopApplicationRequest request)
    {
        ShopAgreementSigningValidation.Validate(request.AgreementSigning,request.AgreementVersion);
        ShopApplicationImageValidation.Validate(request.Logo);
        ShopApplicationImageValidation.Validate(request.BusinessLicense);
        ShopApplicationImageValidation.Validate(request.Storefront);
        if (request.Id == Guid.Empty) throw new ShopRegistrationException("申请标识无效。", 400);
        Required(request.Name, 400, "店铺名称");
        if (request.HostingMode is not ("platform" or "self")) throw new ShopRegistrationException("请选择有效的服务器承载方式。", 400);
        if (request.Location is null || request.Location.Length > 500) throw new ShopRegistrationException("店铺位置最多 500 字。", 400);
        RequireCoordinates(request.Latitude, request.Longitude);
        if (request.AgreementVersion?.Length > 100) throw new ShopRegistrationException("协议版本无效。", 400);
        if(ExternalUrlError(request.HostingMode,request.ExternalUrl) is {} urlError)
            throw new ShopRegistrationException(urlError,400);
        Required(request.ContactName, 200, "联系人");
        Required(request.Phone, 50, "联系电话");
        if (request.Description is null || request.Description.Length > 4000)
            throw new ShopRegistrationException("申请说明最多 4000 字。", 400);
    }

    public static string? ExternalUrlError(string hostingMode,string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        if(hostingMode!="self")return "仅自有主机可填写对外访问线路。";
        var url=value.Trim();
        if(url.Length>400||url.Any(char.IsWhiteSpace)||!Uri.TryCreate(url,UriKind.Absolute,out var uri)
            ||uri.Scheme is not ("http" or "https")||string.IsNullOrEmpty(uri.Host)
            ||!string.IsNullOrEmpty(uri.UserInfo)||!string.IsNullOrEmpty(uri.Fragment))
            return "对外访问线路请填写有效的 HTTP 或 HTTPS 网址（最多 400 字，不含账号密码或片段）。";
        return null;
    }

    private static void Required(string? value, int max, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > max)
            throw new ShopRegistrationException($"请填写{name}（最多 {max} 字）。", 400);
    }
}

public sealed record ApplicationCategoryOption(int Id, string Name);
public sealed record ShopApplicationOptions(List<ApplicationCategoryOption> Categories, string AgreementVersion, string AgreementName);
public sealed record UploadShopAgreementRequest(string FileName, byte[] Content);

public sealed record ShopApplicationImage(string FileName, byte[] Content);

public sealed record ShopApplicationFile(string FileName, byte[] Content, string ContentType);
public sealed record ShopAgreementSigning(string SignerName, bool Confirmed, byte[]? SignaturePng = null, ShopApplicationFile? SignedFile = null);
