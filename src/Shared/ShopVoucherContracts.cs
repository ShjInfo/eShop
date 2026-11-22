namespace eShop.Shop.API;

public sealed record ShopVoucherLineInput(string AccountCode, decimal Debit, decimal Credit,
    long? SupplierId = null, long? CustomerId = null, long? ProductId = null, long? WarehouseId = null,
    string? AuxiliaryKey = null, string? Summary = null);
public sealed record ShopVoucherDraft(Guid VoucherKey, DateOnly VoucherDate, ShopVoucherLineInput[] Lines, string? Memo = null);
public sealed record ShopVoucherReversal(string Reason);
public sealed record ShopVoucherHeader(long Id, Guid VoucherKey, string? VoucherNumber, string VoucherDate,
    long PeriodId, string SourceType, Guid SourceId, int Status, decimal TotalDebit, decimal TotalCredit,
    bool IsReversal, long? ReversalOfVoucherId, DateTime? PostedOnUtc, Guid? PostedBy, string? Memo);
public sealed record ShopVoucherEntry(int LineNo, long AccountId, string AccountCode, decimal Debit, decimal Credit,
    string CurrencyCode, long? SupplierId, long? CustomerId, long? ProductId, long? WarehouseId, string? AuxiliaryKey, string? Summary,
    string? AccountName = null);
public sealed record ShopVoucherFinding(string Title, string Evidence, string Explanation, string NextStep);
public sealed record ShopVoucherDetail(ShopVoucherHeader Header, ShopVoucherEntry[] Lines, ShopVoucherFinding? Finding = null);
public sealed record ShopVoucherPage(int PageIndex, int PageSize, long Total, ShopVoucherHeader[] Items);
