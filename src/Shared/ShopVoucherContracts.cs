namespace eShop.Shop.API;

public sealed record ShopVoucherLineInput(string AccountCode, decimal Debit, decimal Credit,
    long? SupplierId = null, long? CustomerId = null, long? ProductId = null, long? WarehouseId = null,
    string? AuxiliaryKey = null, string? Summary = null);
public sealed record ShopVoucherDraft(Guid VoucherKey, DateOnly VoucherDate, ShopVoucherLineInput[] Lines, string? Memo = null,
    ShopVoucherDocumentUpload[]? Documents = null);
public sealed record ShopVoucherReversal(string Reason);
public sealed record ShopVoucherHeader(long Id, Guid VoucherKey, string? VoucherNumber, string VoucherDate,
    long PeriodId, string SourceType, Guid SourceId, int Status, decimal TotalDebit, decimal TotalCredit,
    bool IsReversal, long? ReversalOfVoucherId, DateTime? PostedOnUtc, Guid? PostedBy, string? Memo);
public sealed record ShopVoucherEntry(int LineNo, long AccountId, string AccountCode, decimal Debit, decimal Credit,
    string CurrencyCode, long? SupplierId, long? CustomerId, long? ProductId, long? WarehouseId, string? AuxiliaryKey, string? Summary,
    string? AccountName = null);
public sealed record ShopVoucherFinding(string Title, string Evidence, string Explanation, string NextStep);
public sealed record ShopVoucherFundSource(long Id, long AccountId, string AccountName, string? Remark,
    DateTime OccurredOnUtc, DateTime CreatedOnUtc);
public sealed record ShopVoucherDocument(Guid DocumentKey, string FileName, string ContentType, int Length, DateTime CreatedOnUtc, int? LineNo = null);
public sealed record ShopVoucherDocumentUpload(Guid DocumentKey, string FileName, string ContentType, byte[] Data,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? LineNo = null);
public sealed record ShopVoucherDetail(ShopVoucherHeader Header, ShopVoucherEntry[] Lines, ShopVoucherFinding? Finding = null,
    ShopVoucherFundSource? FundSource = null, ShopVoucherDocument[]? Documents = null);
public sealed record ShopVoucherPage(int PageIndex, int PageSize, long Total, ShopVoucherHeader[] Items);

// Classification-only adjustments: the source voucher and cash ledger remain intact.
public sealed record ShopVoucherCorrectionSubmit(Guid CorrectionKey,Guid OriginalVoucherKey,DateOnly PostingDate,
    string Reason,string Evidence,ShopVoucherLineInput[] Lines,string? ReviewMode=null);
public sealed record ShopVoucherCorrectionReview(long Version,bool Approve,string Note);
public sealed record ShopVoucherCorrectionPost(long Version);
public sealed record ShopVoucherCorrection(Guid CorrectionKey,Guid OriginalVoucherKey,string OriginalVoucherNumber,
    DateOnly PostingDate,string Reason,string Evidence,ShopVoucherLineInput[] Lines,string OriginalHash,string RequestHash,
    string State,long Version,Guid SubmittedBy,DateTimeOffset SubmittedAtUtc,Guid? ReviewedBy=null,
    string? ReviewNote=null,DateTimeOffset? ReviewedAtUtc=null,Guid? ResultVoucherKey=null,string ReviewMode="Independent");
public sealed record ShopVoucherCorrectionPolicy(bool HasAccountant,bool HasAdvisorService,string DefaultMode,string Notice);
