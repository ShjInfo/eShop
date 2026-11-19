using eShop.ClientApp.Services.Shops;

namespace eShop.ClientApp.Models.Catalog;

public sealed record CatalogPromotionDetail(string Title, string Description);

public partial class CatalogItem
{
    public IReadOnlyList<CatalogPromotionDetail> GetPromotionDetails(Func<decimal, string> money)
    {
        var details = new List<CatalogPromotionDetail>();
        if (CanUseCoupons) details.Add(new("券 · 优惠券", "本商品允许使用符合条件的优惠券。券码、适用条件与最终优惠金额以结算确认为准。"));
        if (Bundle is { } bundle)
            details.Add(new("组 · 组合优惠", $"每组价格：{money(bundle.TotalPrice)}。每组包含：{bundle.Contents}。加购一次加入完整一组，组合价不重复叠加成员单品活动。"));
        else if (HasBundleOffer)
            details.Add(new("组 · 组合优惠", "本商品可按组合价购买，成员数量和组合总价以对应组合详情为准。"));
        if (Variants?.Offer is { } offer && offer.StartsAt < offer.EndsAt && offer.Discount > 0 && (!offer.IsPercentage || offer.Discount <= 100))
        {
            var title = offer.IsPercentage ? offer.Discount == 100 ? "免单" : "限折" : "直降";
            var rule = offer.IsPercentage ? offer.Discount == 100 ? "活动期间优惠单价为0。" : $"按{(100 - offer.Discount) / 10:0.####}折计价（减价{offer.Discount:0.####}%）。"
                : $"每件减{money(offer.Discount)}，最低减至0。";
            var status = _promotionAt < offer.StartsAt ? "预告 · 尚未开始" : _promotionAt >= offer.EndsAt ? "已结束" : "进行中";
            details.Add(new($"{title} · {status}", $"{rule} 开始：{offer.StartsAt.ToLocalTime():yyyy-MM-dd HH:mm}；结束：{offer.EndsAt.ToLocalTime():yyyy-MM-dd HH:mm}。开始前及结束后按正常价格规则计算。"));
        }
        var tiers = Variants?.QuantityPrices?.Where(row => row.MinimumQuantity >= 2).OrderBy(row => row.MinimumQuantity).ToArray() ?? [];
        if (tiers.Length > 0)
            details.Add(new("满减 · 满件阶梯价", string.Join("；", tiers.Select(row => $"满{row.MinimumQuantity}件，每件{money(row.UnitPrice)}")) + "。按达到的最高数量档位计价，再计算规格加减价和有效的限时优惠；不是订单满金额立减。"));
        foreach (var tag in BenefitTags.Where(tag => tag.Label is "尝" or "奖"))
            details.Add(new(tag.Label == "尝" ? "尝 · 试用活动" : "奖 · 购买抽奖", tag.Description));
        if (details.Count == 0) details.Add(new("促销活动", "本商品暂无已配置的促销活动。"));
        else details.Add(new("价格与参与说明", "基础价／满件阶梯价 → 规格及属性组合加减价 → 有效期内限折、直降或免单 → 适用优惠券。最终金额以服务端购物车和结算确认为准。尝、奖按店铺公布规则参与，当前页面不执行延期扣款或自动抽奖发奖。"));
        return details;
    }
}
