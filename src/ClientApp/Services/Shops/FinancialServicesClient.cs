using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using eShop.Platform.Finance;
using eShop.Shop.API;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    internal Task<T> FinancialServiceAsync<T>(string path,CancellationToken ct,object input=null,HttpMethod method=null)
    {
        HttpContent body=null;
        if(input is not null)
        {
            body=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(input,FinancialServiceJsonContext.Default.GetTypeInfo(input.GetType())));
            body.Headers.ContentType=new("application/json");
        }
        return SendAsync(method??(input is null?HttpMethod.Get:HttpMethod.Post),path,body,
            (JsonTypeInfo<T>)FinancialServiceJsonContext.Default.GetTypeInfo(typeof(T)),ct,"api/financial-services",shopOperation:true);
    }
}
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(FinancialAdvisor[]))]
[JsonSerializable(typeof(FinancialAdvisor))]
[JsonSerializable(typeof(FinancialAdvisorRegistration))]
[JsonSerializable(typeof(FinancialServiceCase[]))]
[JsonSerializable(typeof(FinancialServiceCase))]
[JsonSerializable(typeof(FinancialServiceCreate))]
[JsonSerializable(typeof(FinancialServiceGrantRequest))]
[JsonSerializable(typeof(FinancialServiceVersion))]
[JsonSerializable(typeof(FinancialServiceAdviceRequest))]
[JsonSerializable(typeof(FinancialServiceReviewRequest))]
[JsonSerializable(typeof(FinancialServiceMaterial))]
[JsonSerializable(typeof(ShopVoucherDocumentUpload))]
internal partial class FinancialServiceJsonContext:JsonSerializerContext;
