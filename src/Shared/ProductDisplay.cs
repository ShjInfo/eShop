using System.Globalization;

namespace eShop.ProductDisplay;

public sealed record DisplayOffer(bool IsPercentage, decimal Discount, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
public sealed record DisplayTier(int MinimumQuantity, decimal UnitPrice);
public sealed record DisplayBadge(string Label, string Description);
public sealed record ProductDisplayInput(decimal Price, DisplayOffer? Offer = null, DisplayTier[]? Tiers = null,
    bool HasPriceOptions = false, bool AllowsCoupons = false, bool HasBundle = false, string TrialMode = "None",
    bool HasLottery = false, decimal? AverageRating = null, bool AllowsRatings = true,
    string? TrialTerms = null, string? LotteryTerms = null);
public sealed record ProductDisplayState(decimal Price, bool HasActiveOffer, string PriceCaption, DisplayBadge[] Badges,
    int RatingStars, string RatingDescription, string Note, DateTimeOffset? CountdownTarget, bool Upcoming);

public static class ProductDisplayPresenter
{
    public static ProductDisplayState Present(ProductDisplayInput input, DateTimeOffset now)
    {
        var offer = input.Offer;
        var valid = offer is not null && input.Price >= 0 && offer.Discount > 0 &&
            (!offer.IsPercentage || offer.Discount <= 100) && offer.StartsAt < offer.EndsAt;
        var active = valid && offer!.StartsAt <= now && now < offer.EndsAt;
        var upcoming = valid && now < offer!.StartsAt;
        var price = active ? offer!.IsPercentage
            ? decimal.Round(input.Price * (1 - offer.Discount / 100), 4, MidpointRounding.AwayFromZero)
            : Math.Max(0, input.Price - offer.Discount) : input.Price;
        active &= price < input.Price;
        var tier = input.Tiers?.Where(row => row.MinimumQuantity >= 2 && row.UnitPrice >= 0 && row.UnitPrice < input.Price)
            .MinBy(row => row.MinimumQuantity);
        var tags = new List<DisplayBadge>();
        if (input.AllowsCoupons) tags.Add(new("券", "可用优惠券，使用条件及优惠金额以结算为准。"));
        if (input.HasBundle) tags.Add(new("组", "可按组合价购买，具体组合商品及价格以组合详情为准。"));
        if (input.TrialMode == "TryBeforeBuying") tags.Add(new("尝", "先尝后买：先试用或体验，满意后再决定购买；具体条件以店铺活动规则为准。"));
        if (input.TrialMode == "PayWhenSatisfied") tags.Add(new("尝", "满意后付款：先购买并体验，满意后再付款；具体体验期限及付款条件以店铺活动规则为准。"));
        if (input.TrialMode != "None" && !string.IsNullOrWhiteSpace(input.TrialTerms))
        {
            var index = tags.FindIndex(tag => tag.Label == "尝");
            if (index >= 0) tags[index] = tags[index] with { Description = tags[index].Description + " " + input.TrialTerms };
        }
        if (input.HasLottery) tags.Add(new("奖", "购买可参与抽奖，参与条件、抽奖次数、奖品及开奖时间以店铺活动规则为准。" +
            (string.IsNullOrWhiteSpace(input.LotteryTerms) ? "" : " " + input.LotteryTerms)));
        if (active)
            tags.Add(new(offer!.IsPercentage ? offer.Discount == 100 ? "免单" : "限折" : "直降",
                $"{Headline(offer)}；{offer.StartsAt.ToLocalTime():yyyy-MM-dd HH:mm} 至 {offer.EndsAt.ToLocalTime():yyyy-MM-dd HH:mm}。"));
        else if (upcoming)
            tags.Add(new("预告", $"活动预告：{Headline(offer!)}；{offer!.StartsAt.ToLocalTime():yyyy-MM-dd HH:mm}开始，{offer.EndsAt.ToLocalTime():yyyy-MM-dd HH:mm}结束。"));
        if (tier is not null) tags.Add(new("满减", $"满{tier.MinimumQuantity}件优惠：购买数量达到{tier.MinimumQuantity}件可享阶梯价，具体优惠金额以所选规格及结算为准。"));
        var stars = input.AllowsRatings && input.AverageRating is >= 0 and <= 5
            ? (int)decimal.Round(input.AverageRating.Value, 0, MidpointRounding.AwayFromZero) : 0;
        var rating = !input.AllowsRatings ? "未开放评分" : input.AverageRating is >= 0 and <= 5
            ? $"好评度：{input.AverageRating.Value.ToString("0.#", CultureInfo.CurrentCulture)} / 5（点亮{stars}星）" : "暂无评价";
        var note = active ? $"活动至 {offer!.EndsAt.ToLocalTime():MM-dd HH:mm}" : upcoming
            ? $"{offer!.StartsAt.ToLocalTime():MM-dd HH:mm}开始" : tier is not null ? "按购买数量享对应阶梯价" : "暂无活动";
        var caption = (input.HasPriceOptions ? "基础" : "") + (active ? "优惠价" : "售价");
        return new(price, active, caption, tags.ToArray(), stars, rating, note,
            active ? offer!.EndsAt : upcoming ? offer!.StartsAt : null, upcoming);
    }

    private static string Headline(DisplayOffer offer) => !offer.IsPercentage ? "限时直降" : offer.Discount == 100
        ? "限时免单" : $"限时{((100 - offer.Discount) / 10).ToString("0.##", CultureInfo.CurrentCulture)}折";
}
