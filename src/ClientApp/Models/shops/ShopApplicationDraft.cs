#nullable enable
namespace eShop.ClientApp.Models.Shops;

public sealed record ShopApplicationDraftData(Guid RequestId, string Name = "", string ContactName = "", string Phone = "", string Description = "",
    int? CategoryId = null, string? CategoryName = null, string Location = "", double? Latitude = null, double? Longitude = null, int HostingIndex = -1,
    string? AgreementVersion = null, string? AgreementName = null, ShopApplicationImage? Logo = null, ShopApplicationImage? BusinessLicense = null,
    ShopApplicationImage? Storefront = null, ShopAgreementSigning? AgreementSigning = null, string? ExternalUrl = null);
public sealed record SaveShopApplicationDraftRequest(Guid SaveId, long ExpectedRevision, ShopApplicationDraftData Data);
public sealed record ShopApplicationDraft(long Revision, DateTime? UpdatedOnUtc, ShopApplicationDraftData? Data);
