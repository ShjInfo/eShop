using System.Net.Http.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    internal async Task<StorePickupEntry> RotatePickupEntryAsync(Guid actor,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        if(await ShopStaffAuthorization.GetRoleAsync(db,actor,ct,tx:tx)!="Owner")
            throw new ShopRegistrationException("只有店主可更换入口码。",403);
        var shopId=await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT GlobalShopId FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
        var token=ShopPickup.Token();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.StorePickupEntry(Id,TokenHash) VALUES(1,@hash)
            ON CONFLICT(Id) DO UPDATE SET TokenHash=EXCLUDED.TokenHash
            """,new {hash=ShopPickup.EntryHash(token)},tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"StorePickupEntry",Guid.Empty,"Rotate",actor,null,new{shopId},ct);
        await tx.CommitAsync(ct);
        return new($"STORE:{shopId}:{token}");
    }

    internal async Task<StorePickupEntry> ValidatePickupEntryAsync(StorePickupEntry request,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await RequirePickupEntryAsync(db,null,request.Code,ct);
        return request;
    }

    internal async Task<StorePickupProduct> FindPickupProductAsync(StorePickupBarcode request,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await RequirePickupEntryAsync(db,null,request.EntryCode,ct);
        var code=request.Barcode?.Trim();
        if(string.IsNullOrEmpty(code)||code.Length>128||code.Any(char.IsControl))
            throw new ShopRegistrationException("商品条码无效。",400);
        var products=(await db.QueryAsync<int>(new CommandDefinition("""
            SELECT Id::int FROM dbo.Product WHERE Published AND NOT Deleted AND (Gtin=@code OR Sku=@code)
            ORDER BY Id LIMIT 2
            """,new{code},cancellationToken:ct))).ToArray();
        return products.Length switch
        {
            1=>new(products[0]),
            0=>throw new ShopRegistrationException("本店未找到该条码对应的在售商品。",404),
            _=>throw new ShopRegistrationException("条码对应多个商品，请手动选择商品。",409)
        };
    }

    private static async Task RequirePickupEntryAsync(NpgsqlConnection db,NpgsqlTransaction? tx,string? code,CancellationToken ct)
    {
        if(!ShopPickup.TryReadCode(code,"STORE",out var shopId,out var token) ||
            !await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.StorePickupEntry e JOIN dbo.ShopInstance s ON s.Id=1
                    WHERE e.TokenHash=@hash AND s.GlobalShopId=@shopId AND s.IsActive AND s.InventoryEnabled)
                """,new{shopId,hash=ShopPickup.EntryHash(token)},tx,cancellationToken:ct)))
            throw new ShopRegistrationException("请在本店扫描有效的店铺入口码。",403);
    }

    private static async Task<StoreOrder> ReadPickupAsync(NpgsqlConnection db,NpgsqlTransaction tx,StoreOrder order,Guid id,CancellationToken ct)
    {
        var detail=await db.QuerySingleOrDefaultAsync<PickupView>(new CommandDefinition("""
            SELECT CASE WHEN p.CompletedAt IS NOT NULL THEN 'completed'
                        WHEN o.OrderStatus=4 THEN 'closed'
                        WHEN p.RefundKey IS NOT NULL OR p.ExpiresAt<=clock_timestamp() THEN 'refund_pending'
                        WHEN o.PaymentStatus=2 THEN 'ready' ELSE 'pending' END AS Status,
                CASE WHEN o.OrderStatus=2 AND o.PaymentStatus=2 AND p.CompletedAt IS NULL AND p.RefundKey IS NULL
                           AND p.ExpiresAt>clock_timestamp() THEN concat('PICKUP:',s.GlobalShopId,':',p.Token) END AS Code,
                CASE WHEN r.RevokedOnUtc IS NULL AND r.ExpiresOnUtc>clock_timestamp() THEN r.Token END AS Receipt
            FROM dbo.StorePickup p JOIN dbo.ShopOrder o ON o.Id=p.OrderId CROSS JOIN dbo.ShopInstance s
            LEFT JOIN dbo.PosElectronicReceipt r ON r.OrderId=o.Id
            WHERE s.Id=1 AND o.ShopOrderKey=@id
            """,new{id},tx,cancellationToken:ct));
        return detail is null ? order : order with {PickupStatus=detail.Status,PickupCode=detail.Code,ElectronicReceiptToken=detail.Receipt};
    }

    internal async Task<StoreOrder> RequestPickupRefundAsync(string subject,Guid id,Uri gateway,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);
        await using(var tx=await db.BeginTransactionAsync(ct))
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
            var row=await db.QuerySingleOrDefaultAsync<PickupRefundState>(new CommandDefinition("""
                SELECT o.Id,o.OrderStatus::int,o.PaymentStatus::int,p.RefundKey
                FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
                JOIN dbo.StorePickup p ON p.OrderId=o.Id
                WHERE r.Subject=@subject AND r.RequestId=@id FOR UPDATE OF o
                """,new{subject,id},tx,cancellationToken:ct))
                ??throw new ShopRegistrationException("订单不存在。",404);
            if(row.RefundKey is null)
            {
                if(row.OrderStatus!=2||row.PaymentStatus!=2)
                    throw new ShopRegistrationException("只有未核销的已支付自提订单可取消。",409);
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.StorePickup SET RefundKey=gen_random_uuid(),RefundReason='canceled',RefundRequestedAt=clock_timestamp(),NextRefundAttempt=clock_timestamp()
                    WHERE OrderId=@Id
                    """,row,tx,cancellationToken:ct));
            }
            await tx.CommitAsync(ct);
        }
        await ProcessPickupRefundsAsync(db,gateway,ct,id);
        return await ReadPendingPaymentOrderAsync(subject,id,ct);
    }

    private static readonly HttpClient RefundClient=new(new HttpClientHandler { AllowAutoRedirect=false })
        { Timeout=TimeSpan.FromSeconds(8) };

    internal static async Task ProcessPickupRefundsAsync(NpgsqlConnection db,Uri gateway,CancellationToken ct,Guid? orderKey=null)
    {
        for(var i=0;i<(orderKey.HasValue?1:8);i++)
        {
            HostedRefundDispatch? refund;
            await using(var tx=await db.BeginTransactionAsync(ct))
            {
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
                refund=await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH candidate AS (
                        SELECT o.Id,k.PaymentKey,o.PayableAmount-o.RefundedAmount AS Amount
                        FROM dbo.StorePickup p JOIN dbo.ShopOrder o ON o.Id=p.OrderId
                        JOIN dbo.OnlineStockPayment k ON k.ShopOrderId=o.Id AND k.Status='Applied'
                        WHERE o.OrderStatus=2 AND o.PaymentStatus=2 AND p.CompletedAt IS NULL
                          AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey)
                          AND ((p.RefundKey IS NULL AND p.ExpiresAt<=clock_timestamp())
                              OR (p.RefundKey IS NOT NULL AND p.NextRefundAttempt<=clock_timestamp()))
                        ORDER BY p.NextRefundAttempt NULLS LAST,o.Id LIMIT 1 FOR UPDATE OF o SKIP LOCKED
                    )
                    UPDATE dbo.StorePickup p SET RefundKey=COALESCE(p.RefundKey,gen_random_uuid()),
                        RefundReason=COALESCE(p.RefundReason,'expired'),RefundRequestedAt=CASE WHEN p.RefundKey IS NULL THEN clock_timestamp() ELSE p.RefundRequestedAt END,NextRefundAttempt=clock_timestamp()+interval '1 minute'
                    FROM candidate c WHERE p.OrderId=c.Id RETURNING p.RefundKey,c.PaymentKey,c.Amount
                    """,new{orderKey},tx,cancellationToken:ct));
                await tx.CommitAsync(ct);
            }
            if(refund is null)return;
            await SendHostedRefundAsync(db, gateway, refund, ct);
        }
    }

    private static async Task SendHostedRefundAsync(NpgsqlConnection db, Uri gateway, HostedRefundDispatch refund, CancellationToken ct)
    {
        try
        {
            using var response = await RefundClient.PostAsJsonAsync(new Uri(gateway, $"/api/payments/{refund.PaymentKey:D}/refunds"),
                new { refundId = refund.RefundKey, refund.Amount, refund.ReturnKey }, ct);
            response.EnsureSuccessStatusCode();
            await RecordHostedRefundSubmissionAsync(db, refund.RefundKey, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning("Hosted refund {0} will retry: {1}", refund.RefundKey, error.GetType().Name);
        }
    }

    private sealed record PickupView(string Status,string? Code,string? Receipt);
    private sealed record PickupRefundState(long Id,int OrderStatus,int PaymentStatus,Guid? RefundKey);
    private sealed record HostedRefundDispatch(Guid RefundKey,Guid PaymentKey,decimal Amount)
    {
        public Guid? ReturnKey { get; init; }
    }
}

public sealed partial class PlatformAdminRepository
{
    internal async Task<bool> PickupIsOpenAsync(int shopId,CancellationToken ct)
        => await PickupEnabledAsync(shopId,ct) && (await BusinessStatusAsync(shopId,false,ct))?.IsOpen == true;

    internal async Task<bool> PickupEnabledAsync(int shopId,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);
        return await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM dbo.Shop WHERE Id=@shopId AND SupportsPickup AND NOT IsDisabled)
            """,new{shopId},cancellationToken:ct));
    }
}
