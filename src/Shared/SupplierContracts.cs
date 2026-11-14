namespace eShop.Suppliers;

public sealed record SupplierOption(long Id,string Name);
public sealed record SupplierProductRef(int Id,string Name);
public sealed record SupplierDocumentInfo(string Kind,string FileName,string ContentType,long Length,DateTime UpdatedOnUtc);
public sealed record ShopSupplier(long Id,string Name,string Contact,string Phone,string BusinessLicense,string TaxRegistration,string ProductionLicense,string InspectionReport,string CustomerReviews,long Revision,DateTime UpdatedOnUtc,List<SupplierProductRef> Products,List<SupplierDocumentInfo> Documents)
{
#nullable enable annotations
    public string? TaxId { get; init; }
    public string? BankName { get; init; }
    public string? BankAccount { get; init; }
    public string? Address { get; init; }
    public string? Email { get; init; }
#nullable restore annotations
    public int PaymentTermsDays { get; init; }
    public decimal CreditLimit { get; init; }
    public bool IsActive { get; init; } = true;
}
public sealed record SupplierPage(int PageIndex,int PageSize,long Count,List<ShopSupplier> Data);
public sealed record SaveSupplier(string Name,string Contact,string Phone,string BusinessLicense,string TaxRegistration,string ProductionLicense,string InspectionReport,string CustomerReviews,int[] ProductIds,long Revision)
{
#nullable enable annotations
    public SaveSupplierFinance? Finance { get; init; }
#nullable restore annotations
}
#nullable enable annotations
public sealed record SaveSupplierFinance(string? TaxId = null, string? BankName = null, string? BankAccount = null,
    int? PaymentTermsDays = null, decimal? CreditLimit = null, string? Address = null, string? Email = null,
    bool? IsActive = null);
#nullable restore annotations
public sealed record SupplierDocumentUpdate(long Revision,SupplierDocumentInfo Document);
