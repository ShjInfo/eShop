using System.Net.Http.Json;
using System.Text.Json.Serialization;
using eShop.Platform.AI;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    public Task<LedgerRecognitionPrivacyInfo> LedgerRecognitionPrivacyAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get, "/privacy", null, ShopAiJsonContext.Default.LedgerRecognitionPrivacyInfo, ct, "api/personal-ledger-recognition");
    public Task<LedgerRecognitionAnswer> RecognizeLedgerAsync(LedgerRecognitionRequest input, CancellationToken ct)
        => SendAsync(HttpMethod.Post, "", JsonContent.Create(input, ShopAiJsonContext.Default.LedgerRecognitionRequest), ShopAiJsonContext.Default.LedgerRecognitionAnswer, ct, "api/personal-ledger-recognition");
    public Task<LedgerRuleFeedbackResult> ContributeLedgerRuleAsync(LedgerRuleContribution input, CancellationToken ct)
        => SendAsync(HttpMethod.Post, "/contributions", JsonContent.Create(input, ShopAiJsonContext.Default.LedgerRuleContribution), ShopAiJsonContext.Default.LedgerRuleFeedbackResult, ct, "api/personal-ledger-recognition");
    public Task<LedgerRuleCandidate[]> LedgerRecognitionRulesAsync(CancellationToken ct)
        => SendAsync(HttpMethod.Get, "/rules", null, ShopAiJsonContext.Default.LedgerRuleCandidateArray, ct, "api/personal-ledger-recognition");
    public Task<LedgerRuleCandidate> ReviewLedgerRuleAsync(string id, LedgerRuleReview input, CancellationToken ct)
        => SendAsync(HttpMethod.Post, "/rules/" + Uri.EscapeDataString(id) + "/review", JsonContent.Create(input, ShopAiJsonContext.Default.LedgerRuleReview), ShopAiJsonContext.Default.LedgerRuleCandidate, ct, "api/personal-ledger-recognition");
    public Task<OpeningAiAnswer> AskPersonalLedgerAiAsync(PersonalLedgerAiQuestion question,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"",JsonContent.Create(question,ShopAiJsonContext.Default.PersonalLedgerAiQuestion),
            ShopAiJsonContext.Default.OpeningAiAnswer,ct,"api/personal-ledger-ai");
    public Task<OpeningAiAnswer> AskOpeningAiAsync(int shop,OpeningAiQuestion question,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/opening",JsonContent.Create(question,ShopAiJsonContext.Default.OpeningAiQuestion),
            ShopAiJsonContext.Default.OpeningAiAnswer,ct,$"api/shop-ai/{shop}",shopOperation:true);
    public Task<ShopAiUsageSummary> GetOpeningAiUsageAsync(int shop,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"/usage",null,ShopAiJsonContext.Default.ShopAiUsageSummary,ct,$"api/shop-ai/{shop}",shopOperation:true);
}
[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(OpeningAiQuestion))]
[JsonSerializable(typeof(PersonalLedgerAiQuestion))]
[JsonSerializable(typeof(OpeningAiAnswer))]
[JsonSerializable(typeof(ShopAiUsageSummary))]
[JsonSerializable(typeof(LedgerRecognitionPrivacyInfo))]
[JsonSerializable(typeof(LedgerRecognitionRequest))]
[JsonSerializable(typeof(LedgerRecognitionAnswer))]
[JsonSerializable(typeof(LedgerRuleContribution))]
[JsonSerializable(typeof(LedgerRuleFeedbackResult))]
[JsonSerializable(typeof(LedgerRuleCandidate[]))]
[JsonSerializable(typeof(LedgerRuleCandidate))]
[JsonSerializable(typeof(LedgerRuleReview))]
internal partial class ShopAiJsonContext:System.Text.Json.Serialization.JsonSerializerContext;
