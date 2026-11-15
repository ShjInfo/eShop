using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Shops;

public sealed record ShopOperationsTarget(int Id, string Name, bool Direct)
{
    public string DisplayName => Direct ? $"{Name}（直连）" : Name;
}

public sealed class ShopOperationsRequestException(HttpStatusCode status, string message, string problemType = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string ProblemType { get; } = problemType;
}

public sealed partial class ShopRegistrationService
{
    public Task<T> GetOperationAsync<T>(ShopOperationsTarget shop, string path, CancellationToken ct) =>
        SendOperationAsync<T>(shop, HttpMethod.Get, path, null, null, ct);

    public Task<TResult> PutOperationAsync<TRequest, TResult>(ShopOperationsTarget shop, string path,
        TRequest body, string key, CancellationToken ct) =>
        SendOperationAsync<TResult>(shop, HttpMethod.Put, path, JsonContent.Create(body, OperationsJson<TRequest>()), key, ct);

    private Task<T> SendOperationAsync<T>(ShopOperationsTarget shop, HttpMethod method, string path,
        HttpContent body, string key, CancellationToken ct)
    {
        var root = shop.Direct ? "api/shop" : $"api/hosted-shops/{shop.Id}/api/shop";
        return SendAsync(method, path, body, OperationsJson<T>(), ct, root, shop.Direct, key, shopOperation: true);
    }

    private static JsonTypeInfo<T> OperationsJson<T>() =>
        (JsonTypeInfo<T>)ShopOperationsJsonContext.Default.GetTypeInfo(typeof(T));
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ShopCapabilitiesDto))]
[JsonSerializable(typeof(ShopProductExpirySettings))]
[JsonSerializable(typeof(ShopWarehouseDto[]))]
[JsonSerializable(typeof(ShopProductPurchaseDetails))]
[JsonSerializable(typeof(ShopProductPurchaseReadiness))]
[JsonSerializable(typeof(ShopInventoryReconciliation))]
[JsonSerializable(typeof(ShopOpeningLine[]))]
internal partial class ShopOperationsJsonContext : JsonSerializerContext;
