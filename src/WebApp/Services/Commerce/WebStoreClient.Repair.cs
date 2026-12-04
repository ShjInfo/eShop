namespace eShop.WebApp.Services.Commerce;

internal sealed record WebRepairQuote(Guid QuoteId, string Address, string WorkScope, decimal VisitFee,
    decimal LaborRate, int LaborMinutes, string PartName, decimal PartPrice, int PartCount, decimal Total, Guid? InspectionDraftKey);
internal sealed record WebRepairInspection(string Title,string Scope,string Region,string Schedule,string Delivery,decimal Fee,long Revision);
internal sealed record WebRepairPayment(Guid OrderKey, decimal Paid, decimal Prepaid, decimal Refunded, Guid? RefundKey);
internal sealed record WebRepairChange(Guid ChangeId, int PartCount, string Note, decimal Total,
    int LaborMinutes,decimal LaborRate,string PartName,decimal PartPrice);
internal sealed record WebRepairQuantities(bool VisitDone, int LaborMinutes, int PartsUsed, int ExtraPartsUsed,int ExtraLaborMinutes=0);
internal sealed record WebRepairReport(Guid ReportId, WebRepairQuantities Quantities, string Note);
internal sealed record WebRepairEvidence(string Party, string Statement);
internal sealed record WebRepairDispute(Guid Id, string Reason, string? Decision, string State, WebRepairEvidence[] Evidence);
internal sealed record WebRepairOrder(string State, WebRepairQuote Quote, WebRepairPayment Main, WebRepairChange? Change,
    WebRepairPayment? Extra, WebRepairReport? Report, WebRepairQuantities? Accepted, WebRepairDispute? Dispute,bool RepairStarted);

public sealed partial class WebStoreClient
{
    internal Task<WebRepairInspection> RepairInspectionAsync(int shop, Guid draft) =>
        ReadAsync<WebRepairInspection>($"{Root(shop)}/commerce/repair-inspection/{draft:D}");
    internal Task<(byte[] Bytes,string Mime)> RepairInspectionCoverAsync(int shop,Guid draft) =>
        ReadMediaAsync($"{Root(shop)}/commerce/repair-inspection/{draft:D}/cover");

    internal Task<WebRepairQuote> RepairQuoteAsync(int shop, Guid quote) =>
        ReadAsync<WebRepairQuote>($"{Root(shop)}/commerce/repair-quotes/{quote:D}");

    internal Task<WebRepairOrder> RepairOrderAsync(int shop, Guid order, string desk) =>
        ReadAsync<WebRepairOrder>($"{Root(shop)}/{desk switch
        {
            "merchant" => "api/repair/orders", "reviewer" => "api/repair-refunds", _ => "commerce/repair-orders"
        }}/{order:D}");

    internal Task<T> RepairCommandAsync<T>(int shop, string path, object? data = null) =>
        WriteAsync<T>(HttpMethod.Post, $"{Root(shop)}/{path}", data);
}
