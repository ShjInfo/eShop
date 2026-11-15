using eShop.ClientApp.Models.Shops;

namespace eShop.ClientApp.Services.Shops;

public sealed record ChangeApplicationLocation(Guid Id,string Location,double Latitude,double Longitude,string Reason,string ExpectedLocation,double? ExpectedLatitude,double? ExpectedLongitude);
public sealed record ApplicationReviewIssues(Guid ApplicationId,string[] LocationIssues,Guid? SentMessageId);
public interface IShopApplicationLocationService
{
    Task<ApplicationReviewIssues> GetApplicationReviewIssuesAsync(Guid id,CancellationToken ct);
    Task<ShopApplicationSummary> ChangeApplicationLocationAsync(Guid id,ChangeApplicationLocation request,CancellationToken ct);
}
