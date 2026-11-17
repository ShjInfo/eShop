using Dapper;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private sealed record ReviewProduct(string Name, bool AllowsComments, bool AllowsRatings);

    private static async Task<ReviewProduct> ReviewProductAsync(NpgsqlConnection db, NpgsqlTransaction tx, int productId, bool write, CancellationToken ct)
        => await db.QuerySingleOrDefaultAsync<ReviewProduct>(new CommandDefinition("""
            SELECT Name,COALESCE((VariantConfiguration->>'AllowsComments')::boolean,false) AllowsComments,
                COALESCE((VariantConfiguration->>'AllowsRatings')::boolean,false) AllowsRatings
            FROM dbo.Product WHERE Id=@productId AND Published AND NOT Deleted
            """ + (write ? " FOR SHARE" : ""), new { productId }, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("商品不存在或已下架。", 404);

    public async Task<StoreReviewPage> GetReviewsAsync(int? productId, Guid? person, int page, CancellationToken ct,
        string? productName = null, int? rating = null, bool? replied = null,
        DateTimeOffset? from = null, DateTimeOffset? until = null, bool oldestFirst = false, int pageSize = 30)
    {
        if (pageSize is not (10 or 20 or 30 or 50))
            throw new ShopRegistrationException("每页条数须为 10、20、30 或 50。", 400);
        productName = productName?.Trim();
        if (productName?.Length > 400 || productName?.Contains('\0') == true || rating is < 0 or > 5)
            throw new ShopRegistrationException("商品名称或评分筛选条件无效。", 400);
        if (from >= until)
            throw new ShopRegistrationException("评价时间区间无效。", 400);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var product = productId is { } id ? await ReviewProductAsync(db, tx, id, false, ct) : null;
        var direction = oldestFirst ? "ASC" : "DESC";
        const string filteredReviews = """
            FROM dbo.HostedProductReview r JOIN dbo.Product p ON p.Id=r.ProductId
            WHERE (CAST(@productId AS bigint) IS NULL OR r.ProductId=@productId)
                AND (CAST(@productName AS text) IS NULL OR strpos(lower(p.Name),lower(@productName)) > 0)
                AND (CAST(@rating AS integer) IS NULL OR COALESCE(r.Rating,0)=@rating)
                AND (CAST(@replied AS boolean) IS NULL OR (NULLIF(r.Reply,'') IS NOT NULL)=@replied)
                AND (CAST(@fromUtc AS timestamptz) IS NULL OR r.UpdatedOnUtc>=@fromUtc)
                AND (CAST(@untilUtc AS timestamptz) IS NULL OR r.UpdatedOnUtc<@untilUtc)
            """;
        var parameters = new DynamicParameters(new { productId, productName, rating, replied,
            fromUtc = from?.ToUniversalTime(), untilUtc = until?.ToUniversalTime() });
        var totalCount = await db.ExecuteScalarAsync<long>(new CommandDefinition($"SELECT COUNT(*) {filteredReviews}",
            parameters, tx, cancellationToken: ct));
        var totalPages = (totalCount + pageSize - 1) / pageSize;
        var pageIndex = (int)Math.Clamp((long)page, 0, Math.Max(0, totalPages - 1));
        parameters.Add("limit", pageSize);
        parameters.Add("offset", (long)pageIndex * pageSize);
        var rows = (await db.QueryAsync<StoreProductReview>(new CommandDefinition($"""
            SELECT r.ProductId::int,p.Name ProductName,r.Comment,r.Rating,r.UpdatedOnUtc,r.ReviewId,r.Reply
            {filteredReviews}
            ORDER BY r.UpdatedOnUtc {direction},r.ProductId,r.PersonId LIMIT @limit OFFSET @offset
            """, parameters, tx, cancellationToken: ct))).ToArray();
        var own = productId.HasValue && person.HasValue
            ? await db.QuerySingleOrDefaultAsync<StoreReviewInput>(new CommandDefinition("""
                SELECT Comment,Rating FROM dbo.HostedProductReview WHERE ProductId=@productId AND PersonId=@person
                """, new { productId, person }, tx, cancellationToken: ct))
            : null;
        await tx.CommitAsync(ct);
        return new(rows, (long)pageIndex + 1 < totalPages)
        {
            PageIndex = pageIndex,
            TotalPages = totalPages,
            TotalCount = totalCount,
            ProductName = product?.Name,
            AllowsComments = product?.AllowsComments == true,
            AllowsRatings = product is { AllowsComments: true, AllowsRatings: true },
            OwnReview = own
        };
    }

    public async Task<StoreProductReview> SaveReviewAsync(int productId, Guid person, StoreReviewInput input, CancellationToken ct)
    {
        var comment = input.Comment?.Trim() ?? "";
        if (person == Guid.Empty) throw new ShopRegistrationException("请使用注册账号登录后评价。", 403);
        if (comment.Length > 2000 || comment.Contains('\0') || input.Rating is < 1 or > 5 || (comment.Length == 0 && input.Rating is null))
            throw new ShopRegistrationException("请填写评论或选择 1 至 5 分，评论最多 2000 字。", 400);
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var product = await ReviewProductAsync(db, tx, productId, true, ct);
        if (!product.AllowsComments) throw new ShopRegistrationException("该商品未开放评论。", 409);
        if (input.Rating.HasValue && !product.AllowsRatings) throw new ShopRegistrationException("该商品未开放打分。", 409);
        var result = await db.QuerySingleAsync<StoreProductReview>(new CommandDefinition("""
            INSERT INTO dbo.HostedProductReview AS review(ProductId,PersonId,Comment,Rating)
            VALUES(@productId,@person,@comment,@Rating)
            ON CONFLICT(ProductId,PersonId) DO UPDATE SET Comment=EXCLUDED.Comment,
                Rating=CASE WHEN @AllowsRatings THEN EXCLUDED.Rating ELSE review.Rating END,
                UpdatedOnUtc=CURRENT_TIMESTAMP
            RETURNING ProductId::int,@Name AS ProductName,Comment,Rating,UpdatedOnUtc,ReviewId,Reply
            """, new { productId, person, comment, input.Rating, product.Name, product.AllowsRatings }, tx, cancellationToken: ct));
        await db.ExecuteAsync(new CommandDefinition("""
            SELECT dbo.shop_task_event('review',purchase.ShopOrderKey::text,@person,clock_timestamp(),0)
            FROM (SELECT o.ShopOrderKey FROM dbo.ShopOrder o WHERE o.GlobalPersonId=@person AND o.PaymentStatus=2
                AND o.RefundStatus<>2
                AND EXISTS(SELECT 1 FROM dbo.ShopOrderItem i WHERE i.ShopOrderId=o.Id AND i.ProductId=@productId)
                ORDER BY o.Id DESC LIMIT 1) purchase
            """, new { person,productId },tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return result;
    }

    public Task<StoreProductReview> SaveReviewReplyAsync(Guid reviewId, StoreReviewReplyInput input, CancellationToken ct)
    {
        var reply = input.Reply?.Trim() ?? "";
        if (reply.Length is 0 or > 2000 || reply.Contains('\0'))
            throw new ShopRegistrationException("请填写店铺回复，最多 2000 字。", 400);
        return UpdateReviewReplyAsync(reviewId, reply, ct);
    }

    public Task<StoreProductReview> DeleteReviewReplyAsync(Guid reviewId, CancellationToken ct)
        => UpdateReviewReplyAsync(reviewId, null, ct);

    private async Task<StoreProductReview> UpdateReviewReplyAsync(Guid reviewId, string? reply, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<StoreProductReview>(new CommandDefinition("""
            UPDATE dbo.HostedProductReview r SET Reply=@reply
            FROM dbo.Product p WHERE r.ReviewId=@reviewId AND p.Id=r.ProductId
            RETURNING r.ProductId::int,p.Name ProductName,r.Comment,r.Rating,r.UpdatedOnUtc,r.ReviewId,r.Reply
            """, new { reviewId, reply }, cancellationToken: ct))
            ?? throw new ShopRegistrationException("评价不存在。", 404);
    }
}
