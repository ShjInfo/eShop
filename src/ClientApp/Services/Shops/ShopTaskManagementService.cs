using System.Net.Http.Json;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    internal Task<StoreOwnerTask[]> ReadOwnerTasksAsync(int shop,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.StoreOwnerTaskArray,ct,$"api/hosted-shops/{shop}/api/tasks");

    internal Task<StoreOwnerCoupon[]> ReadOwnerCouponsAsync(int shop,CancellationToken ct)=>
        SendAsync(HttpMethod.Get,"/templates",null,EShopJsonSerializerContext.Default.StoreOwnerCouponArray,ct,$"api/hosted-shops/{shop}/api/tasks");

    internal Task<long> SaveOwnerTaskAsync(int shop,StoreTaskInput input,CancellationToken ct)=>
        SendAsync(HttpMethod.Post,"",JsonContent.Create(input,EShopJsonSerializerContext.Default.StoreTaskInput),
            EShopJsonSerializerContext.Default.Int64,ct,$"api/hosted-shops/{shop}/api/tasks");

    internal Task<long> SaveOwnerCouponAsync(int shop,string existing,StoreCouponTemplate input,CancellationToken ct)=>
        SendAsync(existing is null?HttpMethod.Post:HttpMethod.Put,existing is null?"/templates":"/templates/"+Uri.EscapeDataString(existing),
            JsonContent.Create(input,EShopJsonSerializerContext.Default.StoreCouponTemplate),
            EShopJsonSerializerContext.Default.Int64,ct,$"api/hosted-shops/{shop}/api/tasks");
}
