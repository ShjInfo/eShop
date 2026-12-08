#nullable enable
namespace eShop.Platform.AI;

public sealed record LedgerRecognitionRule(string Kind, Dictionary<string, int> Columns, string AmountPrefix = "", string AmountSuffix = "", string Direction = "支出", string Currency = "CNY");
public sealed record LedgerRecognitionRequest(Guid RequestId, string Kind, string Source, string[] Headers, string Text, bool Consent);
public sealed record LedgerRecognitionAnswer(Guid RequestId, string Mode, LedgerRecognitionRule? Rule, string RulesVersion, string TemplateKey,
    AiTokenUsage? Usage, decimal? EstimatedCost, string Notice);
public sealed record LedgerRuleContribution(Guid RequestId, Guid ContributionId, string Source, string[] Headers, LedgerRecognitionRule Rule, bool Consent);
public sealed record LedgerRuleCandidate(string Id, string Status, string Source, string[] Headers, LedgerRecognitionRule Rule, int Confirmations, string Version, DateTimeOffset UpdatedAt);
public sealed record LedgerRuleReview(string Decision, string Reason);
public sealed record LedgerRuleFeedbackResult(bool Accepted, string Notice);
public sealed record LedgerRecognitionPrivacyInfo(bool Available, string Provider, string Model, string Notice);
