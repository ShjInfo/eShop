using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using eShop.Community;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    internal Task<T> CommunityAsync<T>(string path, CancellationToken ct, CommunityCommand input = null)
    {
        HttpContent body = null;
        if (input is not null)
        {
            body = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(input, CommunityJsonContext.Default.CommunityCommand));
            body.Headers.ContentType = new("application/json");
        }
        return SendAsync(input is null ? HttpMethod.Get : HttpMethod.Post, path, body,
            (JsonTypeInfo<T>)CommunityJsonContext.Default.GetTypeInfo(typeof(T)), ct, "api/community-captains", shopOperation: true);
    }
}
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(CommunitySnapshot))]
[JsonSerializable(typeof(CommunityCenterSuggestion))]
[JsonSerializable(typeof(CommunityAccess))]
[JsonSerializable(typeof(CommunityPerson))]
[JsonSerializable(typeof(CommunityDistrict))]
[JsonSerializable(typeof(CommunityCommand))]
[JsonSerializable(typeof(CommunityFile))]
[JsonSerializable(typeof(CommunityServiceSnapshot))]
internal partial class CommunityJsonContext : JsonSerializerContext;
