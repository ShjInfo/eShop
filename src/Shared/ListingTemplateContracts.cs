#nullable enable
namespace eShop.StoreCommerce;

public sealed record ListingEditField(string Key,string Label,string Kind,bool Required,decimal Minimum=0,string[]? Options=null);
public sealed record ListingAgreementCheckpoint(string Key,string Name,string Measure);
public sealed record ListingAgreementLayout(string[] ScopeFields,string[] PricingFields,string[] DeliveryFields,ListingAgreementCheckpoint[] Checkpoints)
{
    public const string EvidencePrefix="evidence_";
}
public sealed record ListingEditTemplate(string Code,int Version,string Name,string Group,string Mode,string Example,string Rule,ListingEditField[] Fields)
{
    public ListingAgreementLayout? Agreement { get; init; }
    public string? ServiceFamily { get; init; }
    public bool DraftOnly { get; init; }
}
public sealed record SaveListingEditDraft(string TemplateCode,int TemplateVersion,string Title,Dictionary<string,string> Fields,long Revision);
public sealed record ListingEditDraft(Guid DraftKey,string TemplateCode,int TemplateVersion,string Title,Dictionary<string,string> Fields,long Revision,DateTime UpdatedAt,string[] MissingFields);
public sealed record ListingEditDraftSummary(Guid DraftKey,string TemplateCode,string Title,long Revision,DateTime UpdatedAt);
public sealed record ListingEditDraftPage(ListingEditDraftSummary[] Items,int Page,bool HasMore);

public sealed record ListingGalleryImage(Guid ImageKey,bool IsPrimary,int DisplayOrder);
public sealed record ListingGallerySample(Guid ImageKey,string Name,string PreviewUrl);
public sealed record ListingGallery(long Revision,ListingGalleryImage[] Images)
{
    public const int ImageLimit=20;
    public const int ImageByteLimit=10*1024*1024;
    public ListingGallerySample[] Samples { get; init; } = [];
}
public sealed record SaveListingGallery(long Revision,Guid[] ImageKeys,Guid? PrimaryImageKey);

public sealed record ListingServiceAgreement(string Title,string Body,long Revision);
public sealed record SaveListingServiceAgreement(string Title,string Body,long Revision);
