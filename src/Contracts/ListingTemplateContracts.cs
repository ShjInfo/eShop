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
public sealed record ListingEditDraft(Guid DraftKey,string TemplateCode,int TemplateVersion,string Title,Dictionary<string,string> Fields,long Revision,DateTime UpdatedAt,string[] MissingFields)
{
    public ListingEditTemplate? Template { get; init; }
}
public sealed record ListingEditDraftSummary(Guid DraftKey,string TemplateCode,string Title,long Revision,DateTime UpdatedAt);
public sealed record ListingEditDraftPage(ListingEditDraftSummary[] Items,int Page,bool HasMore);

public sealed record ListingTrialOffer(Guid DraftKey,string Title,long Revision,decimal Total,string Terms,
    DateTimeOffset? PickupAt,Guid? QuoteKey,int MaxQuantity=1,DateTimeOffset? AppointmentAt=null);
public sealed record ListingTrialCheckout(Guid RequestId,long ExpectedRevision,decimal ExpectedTotal,int Quantity=1,DateTimeOffset? ExpectedSlot=null);
public sealed record ListingTrialOrder(Guid RequestId,decimal Total);

public sealed record ListingGalleryImage(Guid ImageKey,bool IsPrimary,int DisplayOrder);
public sealed record ListingGallerySample(Guid ImageKey,string Name,string PreviewUrl);
public sealed record ListingGallery(long Revision,ListingGalleryImage[] Images)
{
    public const int ImageLimit=20;
    public const int ImageByteLimit=10*1024*1024;
    public ListingGallerySample[] Samples { get; init; } = [];
}
public sealed record SaveListingGallery(long Revision,Guid[] ImageKeys,Guid? PrimaryImageKey);

public sealed record ListingLibraryCopy(string SourceCode, int SourceVersion, string? NewCode);
public sealed record ListingLibraryEdit(long Revision, string Name, string Example, ListingEditField[] Fields);
public sealed record ListingLibraryChange(long Revision, string Action, string? Reason, int[]? ShopIds);
public sealed record ListingLibraryMedia(Guid ImageKey, string Name);
public sealed record ListingLibraryVersion(ListingEditTemplate Template, string Status, long Revision, int[] ShopIds,
    string ContentDigest, ListingLibraryMedia[] Samples);

public static class ListingDraftPreview
{
    private static readonly HashSet<string> DetailKeys = new(StringComparer.Ordinal)
    {
        "description","spec","unit","condition","model","units_per_box","tiers","composition","delivery_day","region",
        "grams","software","audience","formats","system","version","license","access_days","minutes","distance",
        "workers","max_hours","languages","billing","revisions","date","hours","venue","capacity","cancel","program",
        "host_minutes","program_count","pieces","visits","valid_days","rental_days","months","response_hours","days",
        "usage","budget","work","compensation","availability","direction","item","dish_portion","meal_contents",
        "bowl_contents","broth","pieces_per_portion","serving","ingredients","allergens","fulfillment","options"
    };

    public static bool IsInformation(ListingEditTemplate template) => template.Group == "信息发布";

    public static ListingEditField[] Prices(ListingEditTemplate template, ListingEditDraft draft) =>
        IsInformation(template) ? [] : template.Fields
            .Where(field => field.Kind == "money" && draft.Fields.ContainsKey(field.Key)).ToArray();

    public static ListingEditField[] Details(ListingEditTemplate template, ListingEditDraft draft) =>
        template.Fields.Where(field => DetailKeys.Contains(field.Key) && draft.Fields.ContainsKey(field.Key)).ToArray();

    public static string FieldText(ListingEditField field, ListingEditDraft draft) =>
        field.Label + " · " + (field.Kind == "money" ? "¥" : "") + draft.Fields[field.Key];
}

public sealed record ListingServiceAgreement(string Title,string Body,long Revision);
public sealed record SaveListingServiceAgreement(string Title,string Body,long Revision);
