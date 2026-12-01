using System.Globalization;
using System.Text.Json;
using eShop.Shop.API;
using eShop.ShopDesign;

namespace eShop.PlatformAdmin.API;

// Image APIs have one visual prompt, not system/user messages. Audit metadata is
// retained in the job; only the applicable versioned drawing rules and public
// visual facts are projected into this request.
internal static class ShopDesignImagePrompt
{
    internal static string Build(DesignRules rules,string kind,ShopDesignSnapshot snapshot,string brief)
    {
        if(!rules.ImageInstructions.TryGetValue(kind,out var instruction))throw new InvalidOperationException("绘画场景未配置。");
        var lines=new List<string>{instruction,$"店名：『{snapshot.ShopName}』。",$"样式要求：{brief}"};
        if(kind=="logo")lines.Add($"最终成图只有图形标志与『{snapshot.ShopName}』，无其他文字。");
        if(kind is "product" or "promotion"){
            lines.Add($"商品名称：{snapshot.ProductName}。");
            if(kind=="promotion"){
                lines.Add($"商品标价：{snapshot.Price?.ToString("0.##",CultureInfo.InvariantCulture)} {snapshot.Currency}。标价不是最终结算价。");
                if(snapshot.OfferJson is {} json){
                    var offer=JsonSerializer.Deserialize<ShopProductOffer>(json)??throw new InvalidOperationException("优惠资料无效。");
                    var discount=offer.Discount.ToString("0.##",CultureInfo.InvariantCulture);
                    lines.Add(offer.IsPercentage?$"优惠：每件减{discount}%。":$"优惠：每件减{discount} {snapshot.Currency}。");
                    lines.Add($"有效时间：{offer.StartsAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}至{offer.EndsAt.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}，北京时间。");
                }else lines.Add("未配置优惠，不添加优惠文字。");
            }
        }
        return string.Join("\n",lines);
    }
}
