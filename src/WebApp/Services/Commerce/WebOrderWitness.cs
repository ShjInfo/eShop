using System.Globalization;
using System.Text.Json;
using eShop.Chat;
using Microsoft.AspNetCore.WebUtilities;

namespace eShop.WebApp.Services.Commerce;

public sealed partial class WebStoreClient
{
    internal Task<OrderWitnessProof> OrderWitnessAsync(Guid contact,OrderWitnessQuery query) =>
        WriteAsync<OrderWitnessProof>(HttpMethod.Post,$"api/messages/chats/contacts/{contact:D}/witness/order-proof",query);
}

internal static class WebOrderWitness
{
    internal static OrderWitnessScope? Read(string uri)
    {
        var query=QueryHelpers.ParseQuery(new Uri(uri).Query);
        if(!int.TryParse(query.GetValueOrDefault("witnessShop"),NumberStyles.None,CultureInfo.InvariantCulture,out var shop) ||
           !Guid.TryParse(query.GetValueOrDefault("witnessOrder"),out var order)||!Guid.TryParse(query.GetValueOrDefault("witnessVersion"),out var version))
            return null;
        var scope=new OrderWitnessScope(query.GetValueOrDefault("witnessPurpose").ToString(),shop,order,version);
        return scope.IsValid()?scope:null;
    }

    internal static string? Json(OrderWitnessScope? scope) =>
        scope is null?null:JsonSerializer.Serialize(scope,new JsonSerializerOptions(JsonSerializerDefaults.Web));

    internal static string Link(string path,OrderWitnessScope? scope) =>
        scope is null?path:QueryHelpers.AddQueryString(path,new Dictionary<string,string?>
        {
            ["witnessShop"]=scope.ShopId.ToString(CultureInfo.InvariantCulture),["witnessOrder"]=scope.OrderId.ToString("D"),
            ["witnessVersion"]=scope.Version.ToString("D"),["witnessPurpose"]=scope.Purpose
        });
}
