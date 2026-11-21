using System.Net.Http.Json;
using System.Text.Json.Serialization;
using eShop.Shop.Backups;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    public Task<T> RecoveryAsync<T>(int shopId,bool direct,HttpMethod method,string path,CancellationToken ct)=>SendAsync(method,path,null,
        (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)ShopRecoveryJsonContext.Default.GetTypeInfo(typeof(T)),ct,
        direct?"api/shop/recovery":$"api/shop-recovery/{shopId}",direct,shopOperation:true);
    public Task<T> RecoveryAsync<T,TInput>(int shopId,bool direct,HttpMethod method,string path,TInput input,CancellationToken ct)=>SendAsync(method,path,
        JsonContent.Create(input,(System.Text.Json.Serialization.Metadata.JsonTypeInfo<TInput>)ShopRecoveryJsonContext.Default.GetTypeInfo(typeof(TInput))),
        (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)ShopRecoveryJsonContext.Default.GetTypeInfo(typeof(T)),ct,
        direct?"api/shop/recovery":$"api/shop-recovery/{shopId}",direct,shopOperation:true);
}

[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ShopBackupStatus))]
[JsonSerializable(typeof(BackupPolicy))]
[JsonSerializable(typeof(RecoverySubmission))]
[JsonSerializable(typeof(RecoveryDecision))]
[JsonSerializable(typeof(RecoveryCase))]
[JsonSerializable(typeof(RecoveryKeyExport))]
[JsonSerializable(typeof(CloudStorageInput))]
internal partial class ShopRecoveryJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
