using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using eShop.StoreCommerce;

namespace eShop.ClientApp.Services.Shops;

public sealed partial class ShopRegistrationService
{
    internal Task<TranscriptIntakePlan> ReadTranscriptPlanAsync(int shop,Guid draft,CancellationToken ct) =>
        SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.TranscriptIntakePlan,ct,TranscriptIntake.Path(shop,draft),shopOperation:true);

    internal Task<TranscriptIntakeState> ReadTranscriptRequestAsync(int shop,Guid draft,Guid request,CancellationToken ct) =>
        SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.TranscriptIntakeState,ct,
            $"{TranscriptIntake.Path(shop,draft)}/{request:D}",shopOperation:true);

    internal Task<TranscriptIntakeState> UploadTranscriptAsync(int shop,Guid draft,TranscriptUpload upload,CancellationToken ct) =>
        SendAsync(HttpMethod.Post,"",JsonContent.Create(upload,EShopJsonSerializerContext.Default.TranscriptUpload),
            EShopJsonSerializerContext.Default.TranscriptIntakeState,ct,TranscriptIntake.Path(shop,draft),shopOperation:true);

    internal Task ApproveTranscriptAsync(int shop,Guid quote,decimal total,CancellationToken ct) =>
        SendServiceFulfillmentAsync(HttpMethod.Post,TranscriptIntake.QuotePath(shop,quote)+"/approve",new(){["expectedTotal"]=total},ct);

    internal Task<StoreOrder> CheckoutTranscriptAsync(int shop,Guid quote,Guid order,decimal total,CancellationToken ct)
    {
        var body=new JsonObject{["requestId"]=order,["expectedTotal"]=total};
        return SendAsync(HttpMethod.Post,"",new StringContent(body.ToJsonString(),Encoding.UTF8,"application/json"),
            EShopJsonSerializerContext.Default.StoreOrder,ct,TranscriptIntake.QuotePath(shop,quote)+"/checkout",shopOperation:true);
    }

    internal Task<TranscriptAsset> ReadTranscriptAssetAsync(int shop,Guid order,Guid line,Guid version,CancellationToken ct) =>
        SendAsync(HttpMethod.Get,"",null,EShopJsonSerializerContext.Default.TranscriptAsset,ct,
            TranscriptIntake.DeliveryPath(shop,order,line,version),shopOperation:true);
}
