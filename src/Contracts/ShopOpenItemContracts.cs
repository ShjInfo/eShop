namespace eShop.Shop.API;

public sealed record ShopOpenItem(string Kind, Guid ItemKey, string SourceType, Guid SourceId, long? PartyId,
    long? OrderId, string DueDate, decimal Amount, decimal RefundedAmount, decimal SettledAmount, decimal Balance, int Status);
public sealed record ShopOpenItemPage(int PageIndex, int PageSize, long Total, ShopOpenItem[] Items);
public sealed record ShopOpenItemAging(string AsOf, decimal Current, decimal Days0To30, decimal Days31To60,
    decimal Days61To90, decimal Over90, decimal Credits, decimal Total);
public sealed record ShopOpenItemAllocationLine(Guid ItemKey, decimal Amount);
public sealed record ShopOpenItemAllocationRequest(long? FundTransactionId, Guid? CreditPayableKey, ShopOpenItemAllocationLine[] Lines);
public sealed record ShopOpenItemAllocation(Guid AllocationKey, long? FundTransactionId, Guid? SettlementKey,
    Guid? CreditPayableKey, Guid? PayableKey, Guid? ReceivableKey, decimal Amount, DateTime AllocatedOnUtc,
    Guid? AllocatedBy, Guid? VoucherKey, Guid? RefundKey = null, Guid? ReversesAllocationKey = null);
public sealed record ShopOpenItemAllocationResult(ShopOpenItemAllocation[] Items);
