using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static partial class ShopPos
{
    internal static Task<long> CreateCouponCampaignAsync(NpgsqlConnection db, Guid actor, string mode, string key,
        PosCouponCampaign campaign, CancellationToken ct) => WriteAsync(db, actor, mode, "CouponCampaign", key, campaign, async tx =>
    {
        var code = Code(campaign.Code);
        if (LooksLikeGrant(code) || string.IsNullOrWhiteSpace(campaign.Name) || campaign.Name.Trim().Length>100 ||
            !ValidMoney(campaign.Discount) || campaign.Discount<=0 || (campaign.IsPercentage && campaign.Discount>100) ||
            !ValidMoney(campaign.MinimumAmount) || campaign.MinimumUnits<=0 || campaign.ClaimLimit is <1 or >100 ||
            campaign.ProductIds is null || campaign.ProductIds.Any(id => id<=0) ||
            campaign.CategoryIds is null || campaign.CategoryIds.Any(id => id<=0) ||
            campaign.TotalLimit<0 || campaign.AllowedShopId is <=0 || campaign.ExpiresOnUtc<=campaign.StartsOnUtc)
            throw Invalid("活动范围、门槛、有效期或优惠金额无效。");
        var id = await db.ExecuteScalarAsync<long?>(Cmd("""
            INSERT INTO dbo.ShopCoupon(Code,Name,IsPercentage,Discount,Enabled)
            VALUES(@code,@name,@IsPercentage,@Discount,true)
            ON CONFLICT(Code) DO NOTHING RETURNING Id
            """, new { code, name = campaign.Name.Trim(), campaign.IsPercentage, campaign.Discount }, tx, ct))
            ?? throw Conflict("活动码已存在。", "duplicate_request");
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.ShopCouponClaimRule(CouponId,AllowedShopId,ProductIds,CategoryIds,MinimumAmount,
                MinimumUnits,ClaimLimit,StartsOnUtc,ExpiresOnUtc,TotalLimit,Stackable)
            VALUES(@id,@AllowedShopId,@ProductIds,@CategoryIds,@MinimumAmount,@MinimumUnits,@ClaimLimit,@starts,@expires,@TotalLimit,@Stackable)
            """, new { id, campaign.AllowedShopId, campaign.ProductIds, campaign.CategoryIds, campaign.MinimumAmount,
                campaign.MinimumUnits, campaign.ClaimLimit, campaign.TotalLimit, campaign.Stackable, starts = campaign.StartsOnUtc.UtcDateTime,
                expires = campaign.ExpiresOnUtc.UtcDateTime }, tx, ct));
        await Audit(db, tx, actor, "CouponCampaign", Guid.NewGuid(), "Create", new { id, code }, ct);
        return id;
    }, bindMode: false, ct);

    internal static async Task<ClaimedCouponInfo> ClaimCouponAsync(NpgsqlConnection db, Guid person, string raw,
        Guid requestKey, CancellationToken ct)
    {
        if (requestKey == Guid.Empty || string.IsNullOrWhiteSpace(raw) || raw.Trim().Length > 50)
            throw Invalid("请输入有效活动码和领取标识。");
        var code = raw.Trim().ToUpperInvariant();
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        await LockRequestAsync(db, tx, requestKey, ct);
        var rule = await db.QuerySingleOrDefaultAsync<ClaimRule>(Cmd("""
            SELECT c.Id,r.ClaimLimit,r.ExpiresOnUtc,s.GlobalShopId ShopId
            FROM dbo.ShopCoupon c JOIN dbo.ShopCouponClaimRule r ON r.CouponId=c.Id CROSS JOIN dbo.ShopInstance s
            WHERE upper(c.Code)=@code AND s.Id=1 AND s.GlobalShopId>0 AND c.Enabled
                AND r.IssuanceEnabled AND NOT EXISTS(SELECT 1 FROM dbo.ShopTask t WHERE t.CouponId=r.CouponId)
                AND (r.AllowedShopId IS NULL OR r.AllowedShopId=s.GlobalShopId)
                AND statement_timestamp()>=r.StartsOnUtc AND statement_timestamp()<r.ExpiresOnUtc
            FOR UPDATE OF r
            """, new { code }, tx, ct)) ?? throw Conflict("活动券不适用于本店，或已结束。", "coupon_unavailable");
        var prior = await db.QuerySingleOrDefaultAsync<Claimed>(Cmd("""
            SELECT GrantKey,CouponId FROM dbo.ShopCouponGrant WHERE PersonId=@person AND RequestKey=@requestKey
            """, new { person, requestKey }, tx, ct));
        if (prior is not null && prior.CouponId != rule.Id)
            throw Conflict("领取标识已用于其他优惠券。", "duplicate_request");
        if (prior is not null)
        {
            await tx.CommitAsync(ct);
            return new(GrantCode(prior.GrantKey), rule.ExpiresOnUtc);
        }
        if (await db.ExecuteScalarAsync<int>(Cmd("""
            SELECT count(*)::int FROM dbo.ShopCouponGrant WHERE CouponId=@Id AND PersonId=@person
            """, new { rule.Id, person }, tx, ct)) >= rule.ClaimLimit)
            throw Conflict("已达到此活动每人领用上限。", "coupon_person_limit");
        if (await db.ExecuteAsync(Cmd("""
            UPDATE dbo.ShopCouponClaimRule SET IssuedCount=IssuedCount+1 WHERE CouponId=@Id
                AND (TotalLimit=0 OR IssuedCount<TotalLimit)
            """, new { rule.Id }, tx, ct))==0)
            throw Conflict("活动券已领完。","coupon_total_limit");
        var grant = await db.ExecuteScalarAsync<Guid>(Cmd("""
            INSERT INTO dbo.ShopCouponGrant(RequestKey,CouponId,PersonId,ShopId)
            VALUES(@requestKey,@Id,@person,@ShopId) RETURNING GrantKey
            """, new { requestKey, rule.Id, person, rule.ShopId }, tx, ct));
        await Audit(db, tx, person, "CouponGrant", grant, "Claim", new { rule.Id, rule.ShopId }, ct);
        await tx.CommitAsync(ct);
        return new(GrantCode(grant), rule.ExpiresOnUtc);
    }

    internal static async Task<ClaimedCouponInfo[]> ReadClaimedCouponsAsync(NpgsqlConnection db, Guid person, CancellationToken ct)
    {
        var available = await db.QueryAsync<ClaimedWalletRow>(Cmd("""
            SELECT g.GrantKey,r.ExpiresOnUtc FROM dbo.ShopCouponGrant g
            JOIN dbo.ShopCouponClaimRule r ON r.CouponId=g.CouponId JOIN dbo.ShopCoupon c ON c.Id=g.CouponId
            JOIN dbo.ShopInstance s ON s.Id=1 AND s.GlobalShopId=g.ShopId
            WHERE g.PersonId=@person AND g.UsedOrderId IS NULL AND c.Enabled
                AND (r.AllowedShopId IS NULL OR r.AllowedShopId=s.GlobalShopId)
                AND statement_timestamp()>=r.StartsOnUtc AND statement_timestamp()<r.ExpiresOnUtc
            ORDER BY r.ExpiresOnUtc,g.GrantKey
            """, new { person }, null, ct));
        return available.Select(row => new ClaimedCouponInfo(GrantCode(row.GrantKey), row.ExpiresOnUtc)).ToArray();
    }

    internal sealed record ClaimedCouponInfo(string Code, DateTime ExpiresOnUtc);
    private sealed record ClaimedWalletRow(Guid GrantKey, DateTime ExpiresOnUtc);

    private static bool LooksLikeGrant(string? raw) => raw?.Trim() is { Length: 34 } code &&
        code.StartsWith("G-", StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(code.AsSpan(2), "N", out _);
    private static string GrantCode(Guid key) => "G-" + key.ToString("N").ToUpperInvariant();

    private static async Task<Coupon> FindClaimedCouponAsync(NpgsqlConnection db, NpgsqlTransaction? tx, string code,
        long? account, PosSaleLine[] lines, IReadOnlyDictionary<long, decimal> prices, CancellationToken ct,Guid? platformPerson=null)
    {
        if (!Guid.TryParseExact(code.Trim().AsSpan(2), "N", out var key) || account is null&&platformPerson is null)
            throw Conflict("请先识别领取此券的会员。", "coupon_grant_unavailable");
        var rule = await db.QuerySingleOrDefaultAsync<GrantRule>(Cmd("""
            SELECT r.ProductIds,r.CategoryIds,r.MinimumAmount,r.MinimumUnits,r.ExpiresOnUtc,c.IsPercentage,c.Discount
            FROM dbo.ShopCouponGrant g JOIN dbo.ShopCouponClaimRule r ON r.CouponId=g.CouponId
            JOIN dbo.ShopCoupon c ON c.Id=g.CouponId
            JOIN dbo.ShopInstance s ON s.Id=1 AND s.GlobalShopId=g.ShopId
            WHERE g.GrantKey=@key AND (g.PersonId=CAST(@platformPerson AS uuid) OR EXISTS(SELECT 1 FROM dbo.MemberPointAccount a WHERE a.Id=@account AND a.PersonId=g.PersonId))
                AND g.UsedOrderId IS NULL AND c.Enabled AND (r.AllowedShopId IS NULL OR r.AllowedShopId=s.GlobalShopId)
                AND statement_timestamp()>=r.StartsOnUtc AND statement_timestamp()<r.ExpiresOnUtc
            """ + (tx is null ? "" : " FOR UPDATE OF r FOR SHARE OF c"), new { key, account, platformPerson }, tx, ct))
            ?? throw Conflict("此券不适用于本店或会员，或已使用、过期。", "coupon_grant_unavailable");
        var eligible = (await db.QueryAsync<long>(Cmd("""
            SELECT Id FROM dbo.Product WHERE Id=ANY(@ids) AND NOT Deleted
              AND COALESCE((VariantConfiguration->>'AllowsCoupons')::boolean,true)
              AND ((cardinality(@ProductIds)=0 AND cardinality(@CategoryIds)=0)
                   OR Id=ANY(@ProductIds) OR CatalogTypeId=ANY(@CategoryIds))
            """, new { ids = prices.Keys.ToArray(), ProductIds = rule.ProductIds.Cast<long>().ToArray(),
                CategoryIds = rule.CategoryIds.Cast<int>().ToArray() }, tx, ct))).ToHashSet();
        var applicable = lines.Where(line => eligible.Contains(line.ProductId)).ToArray();
        var subtotal = applicable.Sum(line => line.Quantity * prices[line.ProductId]);
        if (subtotal <= 0 || subtotal < rule.MinimumAmount || applicable.Sum(line => line.Quantity) < rule.MinimumUnits)
            throw Conflict("符合券范围的商品金额或件数未达到门槛。", "coupon_grant_threshold");
        var discount = rule.IsPercentage ? decimal.Round(subtotal * rule.Discount / 100, 4, MidpointRounding.AwayFromZero)
            : Math.Min(subtotal, rule.Discount);
        if (discount <= 0) throw Conflict("此券没有可抵扣金额。", "coupon_grant_threshold");
        return new(0, GrantCode(key), discount, rule.ExpiresOnUtc, key) { EligibleProducts = eligible };
    }

    internal static async Task<PosCouponInfo> QuoteClaimedCouponAsync(NpgsqlConnection db, PosCouponQuote quote, CancellationToken ct,Guid? platformPerson=null)
    {
        if (quote.Lines is not { Length: > 0 and <= 100 } || quote.Lines.Any(line => line is null || line.Quantity <= 0 ||
            line.Quantity > 100000 || line.Quantity != decimal.Truncate(line.Quantity)) ||
            quote.Lines.Select(line => line.ProductId).Distinct().Count() != quote.Lines.Length || !LooksLikeGrant(quote.Code))
            throw Invalid("优惠券或商品明细无效。");
        long? account = string.IsNullOrWhiteSpace(quote.MemberCode)||IsPlatformMemberCode(quote.MemberCode) ? null :
            await db.ExecuteScalarAsync<long?>(Cmd("SELECT Id FROM dbo.MemberPointAccount WHERE MemberCode=@code",
                new { code = Code(quote.MemberCode) }, null, ct));
        var prices = (await db.QueryAsync<ChannelPrice>(Cmd("""
            SELECT Id,Price FROM dbo.Product WHERE Id=ANY(@ids) AND NOT Deleted
            """, new { ids = quote.Lines.Select(line => line.ProductId).ToArray() }, null, ct))).ToDictionary(row => row.Id, row => row.Price);
        if (prices.Count != quote.Lines.Length) throw Invalid("优惠券商品不存在。");
        var coupon = await FindClaimedCouponAsync(db, null, quote.Code, account, quote.Lines, prices, ct,platformPerson);
        return new(coupon.Code, coupon.Discount, coupon.ExpiresOnUtc);
    }

    internal static async Task ConsumeClaimedCouponAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid grant, long orderId,
        Guid actor, decimal discount, CancellationToken ct)
    {
        if (await db.ExecuteAsync(Cmd("""
            UPDATE dbo.ShopCouponGrant g SET UsedOrderId=@orderId
            FROM dbo.ShopCouponClaimRule r WHERE r.CouponId=g.CouponId AND g.GrantKey=@grant
                AND g.UsedOrderId IS NULL AND clock_timestamp()<r.ExpiresOnUtc
            """, new { grant, orderId }, tx, ct)) == 0)
            throw Conflict("此券已使用或过期。", "coupon_grant_unavailable");
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.ShopCouponGrantUse(OrderId,GrantKey,Discount) VALUES(@orderId,@grant,@discount)
            """, new { orderId, grant, discount }, tx, ct));
        await Audit(db, tx, actor, "CouponGrant", grant, "Use", new { orderId, discount }, ct);
    }

    internal static async Task RestoreClaimedCouponAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, Guid actor, CancellationToken ct)
    {
        var grant = await db.ExecuteScalarAsync<Guid?>(Cmd("""
            UPDATE dbo.ShopCouponGrant SET UsedOrderId=NULL WHERE UsedOrderId=@orderId RETURNING GrantKey
            """, new { orderId }, tx, ct));
        if (grant is null) return;
        await db.ExecuteAsync(Cmd("UPDATE dbo.ShopCouponGrantUse SET RestoredOnUtc=clock_timestamp() WHERE OrderId=@orderId",
            new { orderId }, tx, ct));
        await Audit(db, tx, actor, "CouponGrant", grant.Value, "Restore", new { orderId }, ct);
    }

    internal static async Task<(Guid Key,decimal Discount)> QuoteOnlineGrantAsync(NpgsqlConnection db,NpgsqlTransaction? tx,
        Guid person,string code,PosSaleLine[] lines,IReadOnlyDictionary<long,decimal> prices,CancellationToken ct)
    {
        var account=await db.ExecuteScalarAsync<long?>(Cmd("SELECT Id FROM dbo.MemberPointAccount WHERE PersonId=@person",
            new {person},tx,ct));
        if(!LooksLikeGrant(code))throw Invalid("领券码无效。");
        var coupon=await FindClaimedCouponAsync(db,tx,code,account,lines,prices,ct,person);
        return (coupon.GrantKey!.Value,coupon.Discount);
    }

    private sealed record ClaimRule(long Id, int ClaimLimit, DateTime ExpiresOnUtc, int ShopId);
    private sealed record Claimed(Guid GrantKey, long CouponId);
    private sealed record GrantRule(Array ProductIds, Array CategoryIds, decimal MinimumAmount, int MinimumUnits,
        DateTime ExpiresOnUtc, bool IsPercentage, decimal Discount);
}
