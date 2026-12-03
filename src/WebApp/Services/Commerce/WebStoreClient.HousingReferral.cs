namespace eShop.WebApp.Services.Commerce;

internal static class HousingReferralOptions
{
    internal static int ShopId(IConfiguration configuration) =>
        configuration.GetValue<bool>("ServiceAgreementPreview:HousingReferralOrdersEnabled")
            ? configuration.GetValue<int>("ServiceAgreementPreview:HousingReferralShopId") : 0;
}

internal sealed record WebReferralQuote(Guid QuoteKey, Guid Counterparty, string SubjectReference, string Scope,
    decimal BaseFee, decimal ResultFee, DateTime BaseDueAt, DateTime? ApprovedAt, bool HasAuthorization);
internal sealed record WebReferralPermission(string SubjectReference, string Scope, DateTime? AuthorizedAt, DateTime? RevokedAt);
internal sealed record WebReferralProof(Guid ProofKey, string Statement, DateTime? AcceptedAt);
internal sealed record WebReferralEvidence(Guid EvidenceKey, string Kind, string ContractReference, string Digest,
    DateTime? BuyerConfirmedAt, DateTime? CounterpartyConfirmedAt);
internal sealed record WebReferralPayment(Guid OrderKey, string Kind, string State, decimal QuotedAmount, decimal PaidAmount,
    decimal RecognizedAmount, decimal RefundedAmount);
internal sealed record WebReferralView(WebReferralQuote Quote, WebReferralPayment[] Payments, WebReferralProof? BaseProof,
    WebReferralEvidence[] Evidence, Guid? VerifiedEvidenceKey, bool FeeFrozen);
internal sealed record WebReferralDocument(Guid Key, string Digest, string Text);
internal sealed record WebReferralResolution(Guid? RefundKey);

public sealed partial class WebStoreClient
{
    internal Task<T> HousingReadAsync<T>(int shop, string path) => ReadAsync<T>($"{Root(shop)}/{path}");

    internal Task<T> HousingPostAsync<T>(int shop, string path, object? data = null) =>
        WriteAsync<T>(HttpMethod.Post, $"{Root(shop)}/{path}", data);

}
