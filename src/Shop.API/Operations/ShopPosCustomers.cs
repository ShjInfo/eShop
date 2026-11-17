using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace eShop.Shop.API;

internal static partial class ShopPos
{
    private const string CustomerOrdersFrom = """
        FROM dbo.ShopOrder o JOIN dbo.PosPayment p ON p.ShopOrderId=o.Id
        JOIN dbo.PosPaymentTender t ON t.PaymentId=p.Id CROSS JOIN dbo.ShopInstance s
        WHERE o.PosCustomerEnabled AND o.GlobalPersonId=@person
        """;
    private const string CustomerOrderColumns = """
        s.GlobalShopId ShopId,o.ShopOrderKey SaleKey,s.Name ShopName,o.ReceiptNumber,
        o.CreatedOnUtc,p.Amount,p.RefundedAmount,p.Status PaymentStatus,t.Method
        """;

    private static async Task BindPosCustomerAsync(NpgsqlConnection db, NpgsqlTransaction tx, PosSaleInput input,
        long orderId, long? member, Guid actor, Guid? verifiedPhone, CancellationToken ct)
    {
        Guid? person = input.MemberCode is not null && member is { } memberId
            ? await db.ExecuteScalarAsync<Guid?>(Cmd("SELECT PersonId FROM dbo.MemberPointAccount WHERE Id=@memberId", new { memberId }, tx, ct))
            : null;
        var source = person.HasValue ? "Member" : "VerifiedPhone";
        person ??= verifiedPhone;
        var customer = person is { } id ? await CustomerIdAsync(db, tx, id, ct) : null;
        var claim = customer.HasValue ? (Guid?)null : Guid.NewGuid();
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.ShopOrder SET PosCustomerEnabled=true,CustomerId=@customer,GlobalPersonId=@person,PosClaimToken=@claim,
                PosClaimExpiresUtc=CASE WHEN @claim IS NOT NULL THEN now()+interval '30 days' END
            WHERE Id=@orderId
            """, new { orderId, person = customer.HasValue ? person : null, customer, claim }, tx, ct));
        if (customer.HasValue)
            await Audit(db, tx, actor, "PosSale", input.SaleKey, "BindCustomer", new { orderId, person, source }, ct);
    }

    private static async Task<Guid?> VerifyPosPhoneAsync(string? raw, Func<string, CancellationToken, Task<Guid?>>? resolvePhone, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var phone = raw.Trim();
        if (phone.Length > 32 || phone.Any(c => !(char.IsAsciiDigit(c) || c is '+' or ' ' or '-' or '(' or ')')))
            throw Invalid("手机号格式无效。");
        return resolvePhone is null ? null : await resolvePhone(phone, ct);
    }

    private static async Task<long?> CustomerIdAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid person, CancellationToken ct)
    {
        await db.ExecuteAsync(Cmd("INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@person) ON CONFLICT(GlobalPersonId) DO NOTHING",
            new { person }, tx, ct));
        return await db.ExecuteScalarAsync<long?>(Cmd("SELECT Id FROM dbo.Customer WHERE GlobalPersonId=@person AND Status=1",
            new { person }, tx, ct));
    }

    internal static async Task<PosMemberIdentity> EnrollPosMemberAsync(NpgsqlConnection db, Guid person, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var member = await GetOrEnrollMemberAsync(db, tx, person, ct);
        await tx.CommitAsync(ct);
        return member;
    }

    private static async Task<PosMemberIdentity> GetOrEnrollMemberAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid person, CancellationToken ct)
    {
        var existing = await db.QuerySingleOrDefaultAsync<PosMemberIdentity>(Cmd(
            "SELECT MemberCode,dbo.member_point_expire(Id) Balance FROM dbo.MemberPointAccount WHERE PersonId=@person", new { person }, tx, ct));
        if (existing is not null)
            return existing;
        // Serialize enrollment for the same person so concurrent retries keep the code.
        var code = "M-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(15));
        return await db.QuerySingleAsync<PosMemberIdentity>(Cmd("""
            INSERT INTO dbo.MemberPointAccount(MemberCode,PersonId) VALUES(@code,@person)
            ON CONFLICT(PersonId) WHERE PersonId IS NOT NULL DO UPDATE SET PersonId=EXCLUDED.PersonId
            RETURNING MemberCode,Balance
            """, new { code, person }, tx, ct));
    }

    internal static async Task EarnOnlinePointsAsync(NpgsqlConnection db, NpgsqlTransaction tx, long order, Guid payment, decimal paid, CancellationToken ct)
    {
        var earned = Points(paid);
        if (earned == 0) return;
        var person = await db.ExecuteScalarAsync<Guid?>(Cmd(
            "SELECT GlobalPersonId FROM dbo.ShopOrder WHERE Id=@order", new { order }, tx, ct));
        if (person is null) return;
        var member = await GetOrEnrollMemberAsync(db, tx, person.Value, ct);
        var account = (await FindMemberAsync(db, tx, member.MemberCode, ct))!.Value;
        await PostPointsAsync(db, tx, account, order, payment, earned, 0, ct);
        await Audit(db, tx, person.Value, "OnlineLoyalty", payment, "Earn", new { order, earned }, ct);
    }

    internal static async Task ReverseOnlinePointsAsync(NpgsqlConnection db, NpgsqlTransaction tx, long order,
        Guid refund, decimal previouslyRefunded, decimal totalRefunded, Guid actor, CancellationToken ct)
    {
        var original = await db.QuerySingleOrDefaultAsync<OnlinePointCredit>(Cmd("""
            SELECT t.AccountId,p.PaidAmount FROM dbo.OnlineStockPayment p
            JOIN dbo.MemberPointTransaction t ON t.EventKey=p.PaymentKey AND t.ShopOrderId=p.ShopOrderId
            WHERE p.ShopOrderId=@order AND p.Status='Applied'
            """, new { order }, tx, ct));
        if (original is null) return;
        var earned = Points(original.PaidAmount - totalRefunded) - Points(original.PaidAmount - previouslyRefunded);
        if (earned == 0) return;
        await PostPointsAsync(db, tx, original.AccountId, order, refund, earned, 0, ct);
        await Audit(db, tx, actor, "OnlineLoyalty", refund, "ReverseEarn", new { order, earned }, ct);
    }

    internal static async Task RedeemOnlinePointsAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid person,
        long order, long points, CancellationToken ct)
    {
        var account = await db.ExecuteScalarAsync<long?>(Cmd(
            "SELECT Id FROM dbo.MemberPointAccount WHERE PersonId=@person", new { person }, tx, ct))
            ?? throw Conflict("会员可用积分不足。", "pos_points_insufficient");
        var key = Guid.NewGuid();
        await PostPointsAsync(db, tx, account, order, key, 0, points, ct);
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.OnlinePointRedemption(ShopOrderId,AccountId,Points) VALUES(@order,@account,@points)
            """, new { order, account, points }, tx, ct));
        await Audit(db, tx, person, "OnlineLoyalty", key, "Redeem", new { order, points }, ct);
    }

    internal static async Task RestoreOnlinePointsAsync(NpgsqlConnection db, NpgsqlTransaction tx, long order,
        decimal fraction, CancellationToken ct)
    {
        var restoration = await db.QuerySingleOrDefaultAsync<PointRestoration>(Cmd("""
            WITH prior AS (
                SELECT AccountId,Restored,GREATEST(0,floor(Points*@fraction)::bigint-Restored) Credit
                FROM dbo.OnlinePointRedemption WHERE ShopOrderId=@order FOR UPDATE
            )
            UPDATE dbo.OnlinePointRedemption d SET Restored=d.Restored+prior.Credit FROM prior
            WHERE d.ShopOrderId=@order AND prior.Credit>0 RETURNING prior.AccountId,prior.Credit
            """, new { order, fraction }, tx, ct));
        if (restoration is null) return;
        var key = Guid.NewGuid();
        await PostPointsAsync(db, tx, restoration.AccountId, order, key, 0, -restoration.Credit, ct);
        await ShopAuditWriter.WriteAsync(db, tx, "OnlineLoyalty", key, "Restore", null, null,
            new { order, restoration.Credit }, ct);
    }

    private sealed record PointRestoration(long AccountId, long Credit);
    private sealed record OnlinePointCredit(long AccountId, decimal PaidAmount);

    internal static async Task<PosCustomerOrderRow[]> CustomerOrdersAsync(NpgsqlConnection db, Guid person,
        DateTimeOffset? before, Guid beforeKey, int beforeShop, int take, CancellationToken ct) =>
        (await db.QueryAsync<PosCustomerOrderRow>(Cmd(
            "SELECT " + CustomerOrderColumns + " " + CustomerOrdersFrom + """
               AND (CAST(@at AS timestamptz) IS NULL OR
                    (o.CreatedOnUtc,o.ShopOrderKey,s.GlobalShopId)<(@at,@beforeKey,@beforeShop))
              ORDER BY o.CreatedOnUtc DESC,o.ShopOrderKey DESC LIMIT @take
            """, new { person, at = before?.UtcDateTime, beforeKey, beforeShop, take }, null, ct))).ToArray();

    internal static async Task<PosCustomerOrderDetail?> CustomerOrderAsync(NpgsqlConnection db, Guid person, Guid saleKey, CancellationToken ct)
    {
        // Both result sets independently enforce ownership. The first is the source of current refund status.
        using var result = await db.QueryMultipleAsync(Cmd(
            "SELECT " + CustomerOrderColumns + " " + CustomerOrdersFrom + " AND o.ShopOrderKey=@saleKey;" + """
            SELECT f.CreatedBy Cashier,o.PosShiftId ShiftId FROM dbo.ShopOrder o JOIN dbo.PosPayment p ON p.ShopOrderId=o.Id
            JOIN dbo.PosPaymentTender t ON t.PaymentId=p.Id JOIN dbo.FundTransaction f ON f.Id=t.FundTransactionId
            WHERE o.PosCustomerEnabled AND o.GlobalPersonId=@person AND o.ShopOrderKey=@saleKey;
            SELECT i.ProductId,i.ProductName,i.Quantity,i.UnitPrice,i.LineTotal Amount FROM dbo.ShopOrderItem i
            JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId
            WHERE o.PosCustomerEnabled AND o.GlobalPersonId=@person AND o.ShopOrderKey=@saleKey ORDER BY i.Id;
            """, new { person, saleKey }, null, ct));
        var order = await result.ReadSingleOrDefaultAsync<PosCustomerOrderRow>();
        if (order is null)
            return null;
        var shift = await result.ReadSingleAsync<CustomerShift>();
        return new(order, shift.Cashier, shift.ShiftId, (await result.ReadAsync<PosCustomerOrderItem>()).ToArray());
    }

    private sealed record CustomerShift(Guid Cashier, long ShiftId);

    internal static async Task<Guid> ClaimCustomerOrderAsync(NpgsqlConnection db, Guid person, Guid code, CancellationToken ct)
    {
        // Commit the attempt separately; misses and rolled-back claims consume the same quota.
        var attempts = await db.ExecuteScalarAsync<int>(Cmd("""
            INSERT INTO dbo.PosClaimThrottle AS throttle(PersonId,WindowStart,Attempts) VALUES(@person,clock_timestamp(),1)
            ON CONFLICT(PersonId) DO UPDATE SET
                Attempts=CASE WHEN throttle.WindowStart<=clock_timestamp()-interval '1 minute' THEN 1 ELSE LEAST(throttle.Attempts+1,9) END,
                WindowStart=CASE WHEN throttle.WindowStart<=clock_timestamp()-interval '1 minute' THEN clock_timestamp() ELSE throttle.WindowStart END
            RETURNING Attempts
            """, new { person }, null, ct));
        if (attempts > 8)
            throw new ShopOperationException("认领操作过于频繁，请稍后重试。", 429, "pos_claim_rate_limited");

        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var customer = await CustomerIdAsync(db, tx, person, ct)
            ?? throw new ShopOperationException("顾客账户当前不可用。", 403, "forbidden");
        var orderKey = await db.ExecuteScalarAsync<Guid?>(Cmd("""
            UPDATE dbo.ShopOrder SET CustomerId=@customer,GlobalPersonId=@person
            WHERE PosClaimToken=@code AND PosClaimExpiresUtc>clock_timestamp() AND GlobalPersonId IS NULL
            RETURNING ShopOrderKey
            """, new { code, person, customer }, tx, ct))
            ?? throw Conflict("该小票无法认领，可能已认领或过期。", "pos_claim_unavailable");
        await Audit(db, tx, person, "PosSale", orderKey, "ClaimCustomer", new { person }, ct);
        await tx.CommitAsync(ct);
        return orderKey;
    }

    internal static async Task SavePosCustomerReviewAsync(NpgsqlConnection db, Guid person, Guid saleKey, long productId,
        PosCustomerReview input, CancellationToken ct)
    {
        var comment = input.Comment?.Trim() ?? "";
        if (comment.Length > 2000 || comment.Contains('\0') || input.Rating is < 1 or > 5 || (comment.Length == 0 && input.Rating is null))
            throw Invalid("请填写评论或选择 1 至 5 分，评论最多 2000 字。");
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        var product = await db.QuerySingleOrDefaultAsync<ReviewPolicy>(Cmd("""
            SELECT COALESCE((p.VariantConfiguration->>'AllowsComments')::boolean,false) AllowsComments,
                COALESCE((p.VariantConfiguration->>'AllowsRatings')::boolean,false) AllowsRatings
            FROM dbo.Product p WHERE p.Id=@productId AND NOT p.Deleted AND EXISTS(
                SELECT 1 FROM dbo.ShopOrderItem i JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId
                JOIN dbo.PosPayment paid ON paid.ShopOrderId=o.Id
                WHERE o.PosCustomerEnabled AND o.GlobalPersonId=@person AND o.ShopOrderKey=@saleKey
                    AND i.ProductId=p.Id AND paid.RefundedAmount<paid.Amount)
            FOR SHARE OF p
            """, new { productId, person, saleKey }, tx, ct))
            ?? throw new ShopOperationException("找不到可评价的商品订单。", 404, "pos_review_not_found");
        if (!product.AllowsComments || input.Rating.HasValue && !product.AllowsRatings)
            throw Conflict("该商品未开放评论或打分。", "pos_review_disabled");
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.HostedProductReview AS review(ProductId,PersonId,Comment,Rating)
            VALUES(@productId,@person,@comment,@Rating)
            ON CONFLICT(ProductId,PersonId) DO UPDATE SET Comment=EXCLUDED.Comment,
                Rating=CASE WHEN @AllowsRatings THEN EXCLUDED.Rating ELSE review.Rating END,UpdatedOnUtc=CURRENT_TIMESTAMP
            """, new { productId, person, comment, input.Rating, product.AllowsRatings }, tx, ct));
        await db.ExecuteAsync(Cmd("""
            SELECT dbo.shop_task_event('review',CAST(@saleKey AS text),@person,clock_timestamp(),0)
            """,new {saleKey,person},tx,ct));
        await tx.CommitAsync(ct);
    }

    private sealed record ReviewPolicy(bool AllowsComments, bool AllowsRatings);
}

internal static class PosCustomerEndpoints
{
    internal static Guid? Customer(HttpContext c) =>
        c.User.IsInRole("Registered") && !c.User.IsInRole("Guests")
        && Guid.TryParse(c.User.FindFirst("global_person_id")?.Value, out var person) && person != Guid.Empty ? person : null;

    internal static RouteGroupBuilder MapPosCustomerOrders(this IEndpointRouteBuilder routes,
        Func<HttpContext, ShopOperationsRepository> repository)
    {
        var group = routes.MapGroup("/api/shop/pos-customer").RequireAuthorization();
        group.AddEndpointFilter(async (invocation, next) =>
        {
            if (Customer(invocation.HttpContext) is null) return Results.Forbid();
            invocation.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(invocation); }
            catch (ShopOperationException error) { return Results.Problem(error.Message, statusCode: error.StatusCode, type: error.Type); }
        });
        group.MapGet("/orders", async (HttpContext c, DateTimeOffset? before, Guid? beforeKey, int? beforeShop, int? take, CancellationToken ct) =>
        {
            await using var db = await repository(c).OpenAsync(ct);
            return Results.Ok(await ShopPos.CustomerOrdersAsync(db, Customer(c)!.Value, before, beforeKey ?? Guid.Empty,
                beforeShop ?? 0, Math.Clamp(take ?? 30, 1, 51), ct));
        });
        group.MapGet("/orders/{saleKey:guid}", async (HttpContext c, Guid saleKey, CancellationToken ct) =>
        {
            await using var db = await repository(c).OpenAsync(ct);
            return await ShopPos.CustomerOrderAsync(db, Customer(c)!.Value, saleKey, ct) is { } order ? Results.Ok(order) : Results.NotFound();
        });
        group.MapPost("/claim", async (HttpContext c, PosOrderClaim input, CancellationToken ct) =>
        {
            await using var db = await repository(c).OpenAsync(ct);
            return Results.Ok(await ShopPos.ClaimCustomerOrderAsync(db, Customer(c)!.Value, input.Code, ct));
        });
        group.MapPost("/member", async (HttpContext c, CancellationToken ct) =>
        {
            await using var db = await repository(c).OpenAsync(ct);
            return Results.Ok(await ShopPos.EnrollPosMemberAsync(db, Customer(c)!.Value, ct));
        });
        group.MapPut("/orders/{saleKey:guid}/products/{productId:long}/review",
            async (HttpContext c, Guid saleKey, long productId, PosCustomerReview input, CancellationToken ct) =>
            {
                await using var db = await repository(c).OpenAsync(ct);
                await ShopPos.SavePosCustomerReviewAsync(db, Customer(c)!.Value, saleKey, productId, input, ct);
                return Results.NoContent();
            });
        return group;
    }
}

internal static class ShopPosPhoneResolver
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });
    internal static async Task<Guid?> ResolveAsync(HttpContext context, string phone, CancellationToken ct)
    {
        var services = context.RequestServices;
        var config = services.GetRequiredService<IConfiguration>();
        var key = config["PosCustomerLookup:Key"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32 ||
            !Uri.TryCreate(config["PosCustomerLookup:IdentityUrl"], UriKind.Absolute, out var authority)
            || authority.Scheme is not ("http" or "https"))
            throw new ShopOperationException("手机号验证服务暂不可用，可清空手机号并使用小票认领。", 503, "pos_identity_unavailable");
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(authority, "/api/identity/internal/pos-customer"))
        { Content = JsonContent.Create(new { phone }) };
        message.Headers.Add("X-Pos-Customer-Key", key);
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await Client.SendAsync(message, budget.Token);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
                return null;
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadFromJsonAsync<Guid>(ct) is var person && person != Guid.Empty ? person : null;
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        throw new ShopOperationException("手机号验证服务暂不可用，可清空手机号并使用小票认领。", 503, "pos_identity_unavailable");
    }
}
