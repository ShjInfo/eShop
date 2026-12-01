namespace eShop.WebApp.Services.Maintenance;

public sealed record WebRegisterShop(string Name,Guid OwnerGlobalPersonId,int ShopCategoryId,int StorageId,int AddressId,string Url,bool SslEnabled=false,string? SecureUrl=null,string? Hosts=null,string? ShortDescription=null,string? FullDescription=null);
public sealed record WebReviewShop(WebRegisterShop? Shop,string? Note);
public sealed record WebShopStatus(bool IsDisabled,string? Reason,long ExpectedRevision);
public sealed record WebShopCategory(string Name,string? Description,bool Published,int DisplayOrder,DateTime UpdatedOnUtc);
public sealed record WebApplicationLocation(Guid Id,string Location,double Latitude,double Longitude,string Reason,string ExpectedLocation,double? ExpectedLatitude,double? ExpectedLongitude);
public sealed record WebCustomerStatus(bool Active,string Reason,bool ExpectedActive,Guid OperationId);
public sealed record WebCustomerRoles(string[] Roles,string[] ExpectedRoles,string Reason);
public sealed record WebCustomerReset(string AdminPassword,string Reason);
public sealed record WebMessageConfiguration(long MaxAttachmentBytes);
public sealed record WebAgreementUpload(string FileName,byte[] Content);
public sealed record WebRuleReview(string Decision,string Reason);
public sealed record WebStorefrontModeration(Guid Revision,bool Hidden,string Reason);
public sealed record WebContactReview(Guid Revision,bool Approved);
public sealed record WebApplicationNotice(Guid Id,string RecipientUserName,string Subject,string Text,Guid? ApplicationId=null);
