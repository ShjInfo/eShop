using System.Text.Json;
using System.Text.Json.Serialization;
using eShop.PlatformBilling;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    internal Task<PlatformFeeReport> ReadPlatformFeeReportAsync(string month, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, "?month=" + Uri.EscapeDataString(month), null,
            PlatformFeeReportJson.Default.PlatformFeeReport, ct, "api/platform/fee-report");
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(PlatformFeeReport))]
internal partial class PlatformFeeReportJson : JsonSerializerContext;
