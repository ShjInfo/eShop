using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public interface IShopApplicationService
{
    Task<ShopApplicationCheckResult> CheckApplicationAsync(ShopApplicationCheckRequest request,CancellationToken ct);
    Task<ShopApplicationDraft> GetDraftAsync(CancellationToken ct);
    Task<ShopApplicationDraft> SaveDraftAsync(SaveShopApplicationDraftRequest request,CancellationToken ct);
    Task<ShopApplicationFile> GetAgreementArchiveAsync(Guid id,string kind,CancellationToken ct);
    Task<ShopApplicationImage> GetApplicationImageAsync(Guid id, string kind, CancellationToken ct);
    Task<ShopApplicationOptions> GetOptionsAsync(CancellationToken ct);
    string PublicUrl(string path);
    Task<string> UploadAgreementAsync(UploadShopAgreementRequest request, CancellationToken ct);
    Task<List<ShopApplicationSummary>> GetApplicationsAsync(bool forReview, CancellationToken ct);
    Task<ShopApplicationSummary> SubmitApplicationAsync(SubmitShopApplicationRequest request, CancellationToken ct);
    Task<ShopApplicationSummary> ReviewApplicationAsync(Guid id, ReviewShopApplicationRequest request, bool approve, CancellationToken ct);
}
