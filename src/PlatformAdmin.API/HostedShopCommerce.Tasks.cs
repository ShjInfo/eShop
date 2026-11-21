using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    public async Task<decimal> QuoteTaskCouponAsync(string subject,Guid person,StoreTaskCouponQuote request,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var revision=await LockCartAsync(db,tx,subject,ct);
        if(revision!=request.Revision)throw new ShopRegistrationException("购物车已变化。",409);
        var cart=await ReadAsync(db,tx,subject,revision,ct);
        var result=await QuoteTaskGrantAsync(db,tx,person,request.Code,cart,ct);
        await tx.CommitAsync(ct);
        return result.Discount;
    }

    private static Task<(Guid Key,decimal Discount)> QuoteTaskGrantAsync(Npgsql.NpgsqlConnection db,Npgsql.NpgsqlTransaction tx,
        Guid person,string code,StoreCart cart,CancellationToken ct)
    {
        if(cart.CouponCode is not null || cart.Items.Any(line=>line.BundleId is not null) || !cart.CanCheckout)
            throw new ShopRegistrationException("任务券请用于可结算的普通商品，且不能同时使用其他优惠券。",409);
        var products=cart.Items.Where(line=>line.AllowsCoupons).GroupBy(line=>line.ProductId).Select(group=>new {
            Id=(long)group.Key,Units=group.Sum(line=>line.Quantity),
            Total=group.Sum(line=>line.Total)
        }).ToArray();
        return ShopPos.QuoteOnlineGrantAsync(db,tx,person,code,products.Select(row=>new PosSaleLine(row.Id,row.Units)).ToArray(),
            products.ToDictionary(row=>row.Id,row=>row.Total/row.Units),ct);
    }

    public async Task<Guid> CreateTaskInviteAsync(Guid person,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var code=await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            INSERT INTO dbo.ShopTaskInviteCode(Inviter) SELECT @person WHERE EXISTS(
                SELECT 1 FROM dbo.ShopOrder WHERE GlobalPersonId=@person AND PaymentStatus=2 AND RefundStatus<>2)
            ON CONFLICT(Inviter) DO UPDATE SET Inviter=EXCLUDED.Inviter RETURNING Code
            """,new {person},tx,cancellationToken:ct))
            ??throw new ShopRegistrationException("完成本店首单后可生成邀请码。",409);
        await tx.CommitAsync(ct);
        return code;
    }

    public async Task<bool> BindTaskInviteAsync(Guid person,Guid code,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@person AS text),751028932))",
            new {person},tx,cancellationToken:ct));
        if(await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.ShopTaskReferral(Invitee,Inviter)
            SELECT @person,Inviter FROM dbo.ShopTaskInviteCode WHERE Code=@code AND Inviter<>@person
              AND NOT EXISTS(SELECT 1 FROM dbo.ShopOrder WHERE GlobalPersonId=@person AND PaymentStatus=2)
            ON CONFLICT(Invitee) DO NOTHING
            """,new {person,code},tx,cancellationToken:ct))==0)
            throw new ShopRegistrationException("邀请码无效、已绑定，或已完成本店首单。",409);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<StoreTaskStatus[]> ListTasksAsync(Guid person,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return (await db.QueryAsync<StoreTaskStatus>(new CommandDefinition("""
            SELECT t.Code,t.Name,t.Kind,t.Threshold,t.Period,c.Name Reward,
                COALESCE(p.Progress,0) Progress,p.CompletedOnUtc,
                (r.TotalLimit>0 AND r.IssuedCount>=r.TotalLimit) SoldOut
            FROM dbo.ShopTask t JOIN dbo.ShopCoupon c ON c.Id=t.CouponId
            JOIN dbo.ShopCouponClaimRule r ON r.CouponId=t.CouponId
            LEFT JOIN dbo.ShopTaskProgress p ON p.TaskId=t.Id AND p.PersonId=@person
                AND p.PeriodKey=dbo.shop_task_period(t.Period,statement_timestamp())
            WHERE t.Enabled ORDER BY t.Id
            """,new {person},cancellationToken:ct))).ToArray();
    }

    public async Task<StoreTaskStatus[]> SignInTaskAsync(Guid person,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        await db.ExecuteAsync(new CommandDefinition("""
            SELECT dbo.shop_task_event('sign_in',CAST(@person AS text)||':'||
                dbo.shop_task_period('daily',statement_timestamp())::text,@person,statement_timestamp(),0)
            """,new {person},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return await ListTasksAsync(person,ct);
    }

    public async Task<long> SaveTaskAsync(StoreTaskInput input,CancellationToken ct)
    {
        var code=input.Code?.Trim().ToUpperInvariant();
        var name=input.Name?.Trim();
        if (string.IsNullOrWhiteSpace(code)||code.Length>40||string.IsNullOrWhiteSpace(name)||name.Length>100||
            input.Kind is not ("sign_in" or "first_order" or "review" or "invite" or "order_count" or "spend_amount")||
            input.Period is not ("once" or "daily" or "weekly" or "monthly")||
            input.Threshold<=0||input.Threshold>=100_000_000_000_000m||decimal.Round(input.Threshold,4)!=input.Threshold||
            (input.Kind!="spend_amount" && decimal.Truncate(input.Threshold)!=input.Threshold)||
            (input.Kind=="first_order"&&(input.Period!="once"||input.Threshold!=1)))
            throw new ShopRegistrationException("任务类型、周期或门槛无效。",400);
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        await db.ExecuteAsync(new CommandDefinition("SELECT Id FROM dbo.ShopTask WHERE Code=@code FOR UPDATE",
            new {code},tx,cancellationToken:ct));
        var coupon=await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            SELECT r.CouponId FROM dbo.ShopCouponClaimRule r JOIN dbo.ShopCoupon c ON c.Id=r.CouponId
            WHERE c.Code=@coupon
            """,new {coupon=input.CouponCode?.Trim().ToUpperInvariant()},tx,cancellationToken:ct))
            ??throw new ShopRegistrationException("活动券模板不存在。",404);
        var id=await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO dbo.ShopTask(Code,Name,Kind,Threshold,Period,CouponId,Enabled)
            VALUES(@code,@name,@Kind,@Threshold,@Period,@coupon,@Enabled)
            ON CONFLICT(Code) DO UPDATE SET Name=EXCLUDED.Name,Enabled=EXCLUDED.Enabled,Kind=EXCLUDED.Kind,
                Period=EXCLUDED.Period,Threshold=EXCLUDED.Threshold,CouponId=EXCLUDED.CouponId
            WHERE (dbo.ShopTask.Kind=EXCLUDED.Kind AND dbo.ShopTask.Period=EXCLUDED.Period
                AND dbo.ShopTask.Threshold=EXCLUDED.Threshold AND dbo.ShopTask.CouponId=EXCLUDED.CouponId)
                OR NOT EXISTS(SELECT 1 FROM dbo.ShopTaskProgress p WHERE p.TaskId=dbo.ShopTask.Id)
            RETURNING Id
            """,new {code,name,input.Kind,input.Threshold,input.Period,coupon,input.Enabled},tx,cancellationToken:ct))
            ??throw new ShopRegistrationException("任务已有顾客进度。可改名或停用，修改奖励和达标规则请新建任务。",409);
        await tx.CommitAsync(ct);
        return id;
    }

    public async Task<StoreTaskStatistics[]> TaskStatisticsAsync(CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        return (await db.QueryAsync<StoreTaskStatistics>(new CommandDefinition("""
            SELECT t.Code,t.Name,t.Enabled,count(g.GrantKey) Issued,count(g.UsedOrderId) Used,
                count(g.GrantKey) FILTER (WHERE g.UsedOrderId IS NULL AND r.ExpiresOnUtc<=statement_timestamp()) Expired
            FROM dbo.ShopTask t JOIN dbo.ShopCouponClaimRule r ON r.CouponId=t.CouponId
            LEFT JOIN dbo.ShopCouponGrant g ON g.SourceTaskId=t.Id GROUP BY t.Id,r.ExpiresOnUtc ORDER BY t.Id
            """,cancellationToken:ct))).ToArray();
    }

    public async Task<StoreTaskCoupon[]> TaskWalletAsync(Guid person,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        var rows = (await db.QueryAsync<StoreTaskCoupon>(new CommandDefinition("""
            SELECT 'G-'||upper(replace(g.GrantKey::text,'-','')) Code,t.Name TaskName,c.Name CouponName,r.ExpiresOnUtc,
                CASE WHEN g.UsedOrderId IS NOT NULL THEN 'used'
                    WHEN r.ExpiresOnUtc<=statement_timestamp() THEN 'expired'
                    WHEN NOT c.Enabled OR r.StartsOnUtc>statement_timestamp() THEN 'unavailable' ELSE 'unused' END Status
            FROM dbo.ShopCouponGrant g JOIN dbo.ShopTask t ON t.Id=g.SourceTaskId
            JOIN dbo.ShopCoupon c ON c.Id=g.CouponId JOIN dbo.ShopCouponClaimRule r ON r.CouponId=c.Id
            JOIN dbo.ShopInstance s ON s.Id=1 AND s.GlobalShopId=g.ShopId
            WHERE g.PersonId=@person ORDER BY g.GrantedOnUtc DESC,g.GrantKey
            """,new {person},cancellationToken:ct))).ToArray();
        var history = await ReadCouponUsesAsync(db,person,ct);
        return rows.Select(row=>row with { History = history.GetValueOrDefault(row.Code) ?? [] }).ToArray();
    }
}
