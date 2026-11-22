namespace eShop.Platform.AI;

public sealed record OpeningAiQuestion(Guid RequestId,string Field,string Question,string? CurrentValue=null);
public sealed record GuidanceRule(string Id,string Title,string Text,string Source);
public sealed record AiTokenUsage(long InputTokens,long CachedInputTokens,long OutputTokens);
public sealed record AiPriceSnapshot(string Version,decimal InputPerMillion,decimal CachePerMillion,decimal OutputPerMillion,string Currency="CNY");
public sealed record OpeningAiAnswer(Guid RequestId,string Source,string Provider,string Model,string Advice,string[] Questions,
    GuidanceRule[] Rules,string RulesVersion,AiTokenUsage? Usage,decimal? EstimatedCost,decimal ShopCharge,string Notice);
public sealed record ShopAiUsageRow(Guid RequestId,string Field,string Provider,string Model,string State,DateTime CreatedAt,
    long? InputTokens,long? CachedInputTokens,long? OutputTokens,decimal? EstimatedCost,decimal ShopCharge,string PriceVersion,string RulesVersion);
public sealed record ShopAiUsageSummary(int ShopId,string Month,long InputTokens,long CachedInputTokens,long OutputTokens,
    decimal EstimatedCost,decimal ReservedCost,decimal ShopCharge,decimal MonthlyBudget,ShopAiUsageRow[] Items);
