using System.Net.Http.Json;
using System.Text.Json.Serialization;
using eShop.Platform.AI;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    public Task<OpeningAiAnswer> AskOpeningAiAsync(int shop,OpeningAiQuestion question,CancellationToken ct)
        =>SendAsync(HttpMethod.Post,"/opening",JsonContent.Create(question,ShopAiJsonContext.Default.OpeningAiQuestion),
            ShopAiJsonContext.Default.OpeningAiAnswer,ct,$"api/shop-ai/{shop}",shopOperation:true);
    public Task<ShopAiUsageSummary> GetOpeningAiUsageAsync(int shop,CancellationToken ct)
        =>SendAsync(HttpMethod.Get,"/usage",null,ShopAiJsonContext.Default.ShopAiUsageSummary,ct,$"api/shop-ai/{shop}",shopOperation:true);
}
[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(OpeningAiQuestion))]
[JsonSerializable(typeof(OpeningAiAnswer))]
[JsonSerializable(typeof(ShopAiUsageSummary))]
internal partial class ShopAiJsonContext:System.Text.Json.Serialization.JsonSerializerContext;
