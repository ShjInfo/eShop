namespace eShop.Platform.AI;

public sealed record OpeningAiQuestion(Guid RequestId,string Field,string Question,string? CurrentValue=null,Guid? VoucherKey=null,DateOnly? PostingDate=null);
public sealed record PersonalLedgerAiQuestion(Guid RequestId,string Scene,string Question);
public sealed record GuidanceRule(string Id,string Title,string Text,string Source);
public sealed record AiTokenUsage(long InputTokens,long CachedInputTokens,long OutputTokens);
public sealed record AiPriceSnapshot(string Version,decimal InputPerMillion,decimal CachePerMillion,decimal OutputPerMillion,string Currency="CNY");
public sealed record VoucherAiDraftLine(string AccountCode,decimal Debit,decimal Credit,string? Summary=null);
public sealed record VoucherAiDraft(string PostingDate,string Reason,string Evidence,VoucherAiDraftLine[] Lines);
public sealed record VoucherEntryAiSuggestion(string Summary,VoucherAiDraftLine[] Lines);
public sealed record OpeningAiAnswer(Guid RequestId,string Source,string Provider,string Model,string Advice,string[] Questions,
    GuidanceRule[] Rules,string RulesVersion,AiTokenUsage? Usage,decimal? EstimatedCost,decimal ShopCharge,string Notice)
{
    public string[] Checks { get; init; }=[];
    public string[] Steps { get; init; }=[];
    public VoucherAiDraft? SuggestedVoucher { get; init; }
    public VoucherEntryAiSuggestion? SuggestedEntry { get; init; }
    public string? DraftNotice { get; init; }
}
public sealed record ShopAiUsageRow(Guid RequestId,string Field,string Provider,string Model,string State,DateTime CreatedAt,
    long? InputTokens,long? CachedInputTokens,long? OutputTokens,decimal? EstimatedCost,decimal ShopCharge,string PriceVersion,string RulesVersion);
public sealed record ShopAiUsageSummary(int ShopId,string Month,long InputTokens,long CachedInputTokens,long OutputTokens,
    decimal EstimatedCost,decimal ReservedCost,decimal ShopCharge,decimal MonthlyBudget,ShopAiUsageRow[] Items);
