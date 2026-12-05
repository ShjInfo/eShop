using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce(string connectionString, bool cashierConfigured = false)
{
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> SchemaGates=new();
    private static readonly ConcurrentDictionary<string,bool> Ready=new();
    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection=new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct);
            await eShop.Shop.API.ShopProductMetadata.EnsureAsync(connection,ct);
            var gate=SchemaGates.GetOrAdd(connectionString,_=>new(1,1));
            await gate.WaitAsync(ct);
            try
            {
                if(!Ready.ContainsKey(connectionString))
                {
                    await using var tx=await connection.BeginTransactionAsync(ct);
                    await connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(751028904)",transaction:tx,cancellationToken:ct));
                    using var stream=typeof(HostedShopCommerce).Assembly.GetManifestResourceStream("PlatformAdmin.API.HostedCommerce.Schema.sql")!;
                    using var reader=new StreamReader(stream);
                    await connection.ExecuteAsync(new CommandDefinition(await reader.ReadToEndAsync(ct),transaction:tx,cancellationToken:ct));
                    await tx.CommitAsync(ct);Ready[connectionString]=true;
                }
            }
            finally{gate.Release();}
            return connection;
        }
        catch{await connection.DisposeAsync();throw;}
    }
    private static async Task<long> LockCartAsync(NpgsqlConnection db,NpgsqlTransaction tx,string subject,CancellationToken ct)
    {
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.HostedCart(Subject) VALUES(@subject) ON CONFLICT DO NOTHING",new{subject},tx,cancellationToken:ct));
        return await db.ExecuteScalarAsync<long>(new CommandDefinition("SELECT Revision FROM dbo.HostedCart WHERE Subject=@subject FOR UPDATE",new{subject},tx,cancellationToken:ct));
    }
    private async Task<StoreCart> ReadAsync(NpgsqlConnection db,NpgsqlTransaction tx,string subject,long revision,CancellationToken ct,bool lockCoupon=false,bool? inventoryEnabled=null)
    {
        var shop = await db.QuerySingleOrDefaultAsync<CartShop>(new CommandDefinition("""
            SELECT DefaultCurrencyCode,InventoryEnabled FROM dbo.ShopInstance WHERE Id=1 AND IsActive
            """, transaction:tx,cancellationToken:ct))
            ?? throw new ShopRegistrationException("店铺已停用。",423);
        var useInventory = inventoryEnabled ?? shop.InventoryEnabled;
        var rows=await db.QueryAsync<CartProduct>(new CommandDefinition("""
            SELECT i.ProductId::int AS ProductId,i.ProductKey,COALESCE(p.Name,'商品已删除') AS Name,COALESCE(p.Price,0) AS UnitPrice,
                i.Quantity,FLOOR(LEAST(CASE WHEN @useInventory THEN COALESCE(b.QuantityAvailable,0)
                    ELSE COALESCE(p.StockQuantity,0) END,2147483647))::int AS AvailableStock,COALESCE(p.Published,false) AS Published,
                COALESCE(p.Deleted,true) AS Deleted,COALESCE(p.ProductKey=i.ProductKey,false) AS KeyMatches,
                COALESCE(p.TrackInventory,true) AS TrackInventory,
                COALESCE((p.VariantConfiguration->>'AllowsCoupons')::boolean,true) AS AllowsCoupons,
                p.VariantConfiguration::text VariantJson,to_json(i.AttributeValueIds)::text AttributeIdsJson
            FROM dbo.HostedCartItem i LEFT JOIN dbo.Product p ON p.Id=i.ProductId
            LEFT JOIN dbo.InventoryBalance b ON b.ProductId=p.Id AND b.WarehouseId=(SELECT Id FROM dbo.Warehouse WHERE IsDefault AND IsActive)
            WHERE i.Subject=@subject ORDER BY i.ProductId,i.SelectionKey;
            """,new{subject,useInventory},tx,cancellationToken:ct));
        var quantities=rows.GroupBy(row=>row.ProductId).ToDictionary(group=>group.Key,group=>group.Sum(row=>row.Quantity));
        var now=DateTimeOffset.UtcNow;
        var items=rows.Select(row=>PriceProduct(row,quantities[row.ProductId],now,useInventory)).ToList();
        await ApplyUniqueGoodsAsync(db,tx,items,ct);
        await ApplyLocalProductTermsAsync(db,tx,items,ct);
        await AddBundleLinesAsync(db,tx,subject,items,useInventory,ct);
        var cart = new StoreCart(revision,shop.DefaultCurrencyCode,items)
        {
            HasPaymentCashier = cashierConfigured && useInventory
        };
        return await PriceAsync(db,tx,subject,cart,lockCoupon,ct);
    }
    public async Task<StoreCart> GetCartAsync(string subject,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var revision=await LockCartAsync(db,tx,subject,ct);var cart=await ReadAsync(db,tx,subject,revision,ct);await tx.CommitAsync(ct);return cart;
    }
    public async Task<StoreCart> ChangeAsync(string subject,StoreCartChange change,CancellationToken ct)
    {
        if((change.BundleId is null ? change.ProductId<=0 : change.BundleId<=0||change.ProductId!=0)||change.Quantity is <0 or >999)throw new ShopRegistrationException("商品或数量无效，数量须为 0 至 999。",400);
        var ids=change.AttributeValueIds??[];
        if(ids.Length>100 || ids.Any(id=>id==Guid.Empty) || ids.Distinct().Count()!=ids.Length || (change.BundleId is not null && ids.Length>0))
            throw new ShopRegistrationException("所选商品属性无效。",400);
        ids=ids.Order().ToArray();
        var selectionKey=SelectionKey(ids);
        var args=new{subject,change.ProductId,change.Quantity,selectionKey,ids};
        await using var db=await OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var revision=await LockCartAsync(db,tx,subject,ct);
        if(change.ExpectedRevision!=revision)throw new ShopRegistrationException("购物车已变化，请刷新后重试。",409);
        if (change.BundleId is { } bundleId)
            return await ChangeBundleAsync(db,tx,subject,bundleId,change.Quantity,revision,ct);
        var previous = await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT Quantity FROM dbo.HostedCartItem WHERE Subject=@subject AND ProductId=@ProductId AND SelectionKey=@selectionKey",
            args,tx,cancellationToken:ct));
        if(change.Quantity==0)await db.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.HostedCartItem WHERE Subject=@subject AND ProductId=@ProductId AND SelectionKey=@selectionKey",args,tx,cancellationToken:ct));
        else
        {
            var product=await db.QuerySingleOrDefaultAsync<SaleProduct>(new CommandDefinition("""
                SELECT p.Id::int,p.ProductKey,p.Name,p.Price,
                    CASE WHEN s.InventoryEnabled THEN COALESCE(b.QuantityAvailable,0) ELSE p.StockQuantity END StockQuantity,
                    p.Published,p.Deleted,(p.TrackInventory OR NOT s.InventoryEnabled) ChecksStock
                FROM dbo.Product p CROSS JOIN dbo.ShopInstance s LEFT JOIN dbo.InventoryBalance b
                    ON b.ProductId=p.Id AND b.WarehouseId=(SELECT Id FROM dbo.Warehouse WHERE IsDefault AND IsActive)
                WHERE p.Id=@ProductId FOR UPDATE OF p
                """,change,tx,cancellationToken:ct));
            if(product is null||product.Deleted||!product.Published)throw new ShopRegistrationException("商品已下架或不存在，请刷新商品列表。",409);
            var existingKey=await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT ProductKey FROM dbo.HostedCartItem WHERE Subject=@subject AND ProductId=@ProductId AND SelectionKey=@selectionKey",args,tx,cancellationToken:ct));
            if(existingKey.HasValue&&existingKey.Value!=product.ProductKey)throw new ShopRegistrationException("原购物车商品已失效，请先移除后重新选择。",409);
            if(product.ChecksStock&&product.StockQuantity<change.Quantity&&change.Quantity>=previous)throw new ShopRegistrationException("商品库存不足，请减少数量。",409);
            if(previous==0&&await db.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT ((SELECT COUNT(*) FROM dbo.HostedCartItem WHERE Subject=@subject)+(SELECT COUNT(*) FROM dbo.HostedCartBundle WHERE Subject=@subject))::int",
                args,tx,cancellationToken:ct))>=100)throw new ShopRegistrationException("本店购物车最多保存 100 种商品。",400);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.HostedCartItem(Subject,ProductId,ProductKey,Quantity,SelectionKey,AttributeValueIds)
                VALUES(@subject,@ProductId,@ProductKey,@Quantity,@selectionKey,@ids)
                ON CONFLICT(Subject,ProductId,SelectionKey) DO UPDATE SET ProductKey=EXCLUDED.ProductKey,Quantity=EXCLUDED.Quantity;
                UPDATE dbo.HostedCart SET Revision=Revision+1 WHERE Subject=@subject;
                """,new{subject,change.ProductId,product.ProductKey,change.Quantity,selectionKey,ids},tx,cancellationToken:ct));
        }
        if(change.Quantity==0)await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.HostedCart SET Revision=Revision+1 WHERE Subject=@subject",new{subject},tx,cancellationToken:ct));
        var cart=await ReadAsync(db,tx,subject,revision+1,ct);
        if(change.Quantity>0)
        {
            var line=cart.Items.Single(line=>line.BundleId is null&&line.ProductId==change.ProductId&&line.AttributeValueIds.SequenceEqual(ids));
            if(line.PricingProblem is { } pricingProblem)throw new ShopRegistrationException(pricingProblem,409);
            if(change.Quantity>previous&&line.SharedStockShortage)
                throw new ShopRegistrationException("商品与套餐共用库存不足，请减少数量。",409);
        }
        await tx.CommitAsync(ct);return cart;
    }
    public async Task<StoreOrder> CheckoutAsync(string subject,Guid person,StoreCheckoutRequest request,CancellationToken ct,
        bool freezePaidAllocation = false, bool localProductsEnabled = false)
    {
        if(request.RequestId==Guid.Empty||person==Guid.Empty||(!request.Pickup&&(request.Shipping is null||string.IsNullOrWhiteSpace(request.Shipping.Recipient)
            ||request.Shipping.Recipient.Length>100||string.IsNullOrWhiteSpace(request.Shipping.Phone)||request.Shipping.Phone.Length>50
            ||string.IsNullOrWhiteSpace(request.Shipping.Address)||request.Shipping.Address.Length>1000)))
            throw new ShopRegistrationException("请填写收件人、联系电话及完整收货地址。",400);
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request));
        await using var db=await OpenAsync(ct);
        await ShopOnlineStock.ExpireOrdersAsync(db, 8, ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        var writeState = await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@RequestId AS text),751028905))",request,tx,cancellationToken:ct));
        var revision=await LockCartAsync(db,tx,subject,ct);
        var prior=await db.QuerySingleOrDefaultAsync<PriorRequest>(new CommandDefinition("SELECT Subject,RequestHash,ShopOrderId FROM dbo.HostedCheckoutRequest WHERE RequestId=@RequestId",request,tx,cancellationToken:ct));
        if(prior is not null)
        {
            if(prior.Subject!=subject||!CryptographicOperations.FixedTimeEquals(prior.RequestHash,hash))throw new ShopRegistrationException("本次提交标识已使用，请刷新订单后重试。",409);
            var existing=await ReadOrderAsync(db,tx,subject,request.RequestId,ct);await tx.CommitAsync(ct);return existing!;
        }
        ShopOperationGate.EnsureInventoryEnabled(writeState);
        if(revision!=request.Revision)throw new ShopRegistrationException("购物车已变化，请刷新结算金额后再提交。",409);
        if(request.Pickup)
        {
            if(!writeState.InventoryEnabled||!cashierConfigured)
                throw new ShopRegistrationException("本店自提结账暂不可用。",409);
            await RequirePickupEntryAsync(db,tx,request.PickupEntryCode,ct);
        }
        await LockCheckoutItemsAsync(db,tx,subject,ct);
        var cart=await ReadAsync(db,tx,subject,revision,ct,lockCoupon:true,inventoryEnabled:writeState.InventoryEnabled);
        if (cart.CouponProblem is { } couponProblem) throw new ShopRegistrationException(couponProblem,409);
        if(cart.Items.FirstOrDefault(line=>line.PricingProblem is not null)?.PricingProblem is { } pricingProblem)
            throw new ShopRegistrationException(pricingProblem,409);
        if(!cart.CanCheckout)throw new ShopRegistrationException("购物车为空或商品已下架、库存不足，请刷新后修改。",409);
        RequireLocalProductTerms(cart,request,localProductsEnabled);
        if (request.Pickup && cart.Items.Any(line => line.PhysicalGood is not null))
            throw new ShopRegistrationException("单件二手商品须办理编号核对发货。", 409);
        var grant= request.GrantCode is { } grantCode
            ? await QuoteTaskGrantAsync(db,tx,person,grantCode,cart,ct) : ((Guid Key,decimal Discount)?)null;
        var couponDiscount=cart.CouponDiscount+(grant?.Discount??0);
        var pricedTotal=cart.Subtotal-couponDiscount;
        var pointDiscount=PosPointPolicy.Discount(request.RedeemPoints);
        if(request.RedeemPoints<0 || (request.RedeemPoints>0 && (!writeState.InventoryEnabled ||
            cart.CurrencyCode!="CNY" || pointDiscount>=pricedTotal)))
            throw new ShopRegistrationException("积分抵扣无效。请保留正数待付款金额。",409);
        if(pricedTotal<=0 || pricedTotal-pointDiscount!=request.ExpectedTotal
            || ((request.ExpectedQuote is not null || cart.CouponCode is not null || cart.Items.Any(line => line.BundleId is not null || line.AttributeValueIds.Length>0 || line.PhysicalGood is not null || line.LocalTerms is not null))
                && !string.Equals(cart.Quote,request.ExpectedQuote,StringComparison.Ordinal)))throw new ShopRegistrationException("商品价格已变化，请刷新并确认最新金额。",409);
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@person) ON CONFLICT(GlobalPersonId) DO NOTHING",new{person},tx,cancellationToken:ct));
        var customer=await db.ExecuteScalarAsync<long?>(new CommandDefinition("SELECT Id FROM dbo.Customer WHERE GlobalPersonId=@person AND Status=1",new{person},tx,cancellationToken:ct))
            ??throw new ShopRegistrationException("当前客户不能在本店下单。",403);
        var number="S"+request.RequestId.ToString("N").ToUpperInvariant();
        var address=request.Pickup ? "{}" : JsonSerializer.Serialize(request.Shipping);
        var orderId=await db.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO dbo.ShopOrder(ShopOrderKey,PlatformOrderGroupKey,PlatformShopOrderKey,CustomerId,GlobalPersonId,OrderNumber,
                CurrencyCode,Subtotal,DiscountAmount,PayableAmount,OrderStatus,PaymentStatus,ShippingAddressJson,StockPaymentDeadline)
            VALUES(@RequestId,@RequestId,@RequestId,@customer,@person,@number,@CurrencyCode,@Subtotal,@CouponDiscount,@Total,1,0,@address,
                CASE WHEN @InventoryEnabled THEN clock_timestamp()+interval '15 minutes' END) RETURNING Id;
            """,new{request.RequestId,customer,person,number,cart.CurrencyCode,cart.Subtotal,CouponDiscount=couponDiscount+pointDiscount,Total=pricedTotal-pointDiscount,address,writeState.InventoryEnabled},tx,cancellationToken:ct));
        await SaveOrderItemsAsync(db,tx,orderId,cart.Items,writeState.InventoryEnabled,ct);
        if (freezePaidAllocation && cart.CurrencyCode == "CNY" && decimal.Round(request.ExpectedTotal, 2) == request.ExpectedTotal)
            await db.ExecuteAsync(new CommandDefinition("""
                WITH weights AS (
                    SELECT i.Id,i.LineTotal,sum(i.LineTotal) OVER() AS total,
                        sum(i.LineTotal) OVER(ORDER BY i.Id ROWS UNBOUNDED PRECEDING) AS tail
                    FROM dbo.ShopOrderItem i WHERE i.ShopOrderId=@orderId
                )
                UPDATE dbo.ShopOrderItem i SET NetPaidAllocation=round(@paid*w.tail/w.total,2)
                    -round(@paid*(w.tail-w.LineTotal)/w.total,2)
                FROM weights w WHERE w.Id=i.Id AND w.total>0
                """, new { orderId, paid = request.ExpectedTotal }, tx, cancellationToken: ct));
        if(request.Pickup)
            await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.StorePickup(OrderId,Token) VALUES(@orderId,@token)",
                new {orderId,token=ShopPickup.Token()},tx,cancellationToken:ct));
        if(grant is { } voucher)
            await ShopPos.ConsumeClaimedCouponAsync(db,tx,voucher.Key,orderId,person,voucher.Discount,ct);
        if(request.RedeemPoints>0)
        {
            try { await ShopPos.RedeemOnlinePointsAsync(db,tx,person,orderId,request.RedeemPoints,ct); }
            catch(ShopOperationException ex) when(ex.Type=="pos_points_insufficient")
            { throw new ShopRegistrationException(ex.Message,ex.StatusCode); }
        }
        await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",request.RequestId,"Checkout",person,null,
            new { OrderStatus = 1, InventoryEnabled = writeState.InventoryEnabled, LineCount = cart.Items.Count },ct);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.HostedCheckoutRequest(RequestId,Subject,RequestHash,ShopOrderId,CouponCode) VALUES(@RequestId,@subject,@hash,@orderId,@CouponCode);
            DELETE FROM dbo.HostedCartItem WHERE Subject=@subject;
            DELETE FROM dbo.HostedCartBundle WHERE Subject=@subject;
            UPDATE dbo.HostedCart SET CouponCode=NULL,Revision=Revision+1 WHERE Subject=@subject;
            """,new{request.RequestId,subject,hash,orderId,CouponCode=request.GrantCode??cart.CouponCode},tx,cancellationToken:ct));
        var result=await ReadOrderAsync(db,tx,subject,request.RequestId,ct);await tx.CommitAsync(ct);return result!;
    }
    private static async Task<StoreOrder?> ReadOrderAsync(NpgsqlConnection db,NpgsqlTransaction tx,string subject,Guid id,CancellationToken ct)
    {
        var order=await db.QuerySingleOrDefaultAsync<StoreOrder>(new CommandDefinition("""
            SELECT r.RequestId,o.OrderNumber,o.PayableAmount AS Total,o.CurrencyCode,o.OrderStatus::int,o.PaymentStatus::int,o.CreatedOnUtc,o.ShippingAddressJson
            FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId WHERE r.Subject=@subject AND r.RequestId=@id;
            """,new{subject,id},tx,cancellationToken:ct));
        if(order is null)return null;
        var physicalGoods = (await db.QueryAsync<UniqueGoodCartOffer>(new CommandDefinition("""
            SELECT i.ProductId::int AS ProductId,v.Id AS VersionId,g.CategoryCode,right(g.UnitNumber,4) AS UnitNumberSuffix,
                v.Model,v.ConditionNote,true AS Sellable
            FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrderItem i ON i.ShopOrderId=r.ShopOrderId
            JOIN dbo.UniquePhysicalGoodVersion v ON v.Id=i.PhysicalGoodVersionId
            JOIN dbo.UniquePhysicalGood g ON g.ProductId=v.ProductId WHERE r.Subject=@subject AND r.RequestId=@id
            """,new{subject,id},tx,cancellationToken:ct))).ToDictionary(g=>g.ProductId);
        var rows=await db.QueryAsync<OrderItem>(new CommandDefinition("""
            SELECT COALESCE(i.ProductId,0)::int AS ProductId,i.ProductName,i.UnitPrice,i.Quantity::int,i.LineTotal AS Total,
                COALESCE(i.BundleSnapshotJson,i.AttributeSnapshotJson) AS AttributeSnapshotJson,i.Id AS OrderItemId,i.LocalTermsJson::text AS LocalTermsJson
            FROM dbo.ShopOrderItem i JOIN dbo.HostedCheckoutRequest r ON r.ShopOrderId=i.ShopOrderId WHERE r.Subject=@subject AND r.RequestId=@id ORDER BY i.Id;
            """,new{subject,id},tx,cancellationToken:ct));
        var items=rows.Select(row=>new StoreOrderLine(row.ProductId,row.ProductName,row.UnitPrice,row.Quantity,row.Total)
        {
            LocalOrderItemId=row.LocalTermsJson is null ? null : row.OrderItemId,
            LocalTerms=row.LocalTermsJson is { } terms ? JsonSerializer.Deserialize<StoreLocalProductTerms>(terms) : null,
            PhysicalGood=physicalGoods.TryGetValue(row.ProductId,out var good)
                ? new(good.VersionId,good.CategoryCode,good.UnitNumberSuffix,good.Model,good.ConditionNote) : null,
            Components=row.ProductId==0 && row.AttributeSnapshotJson is { } snapshot
                ? JsonSerializer.Deserialize<StoreBundleComponent[]>(snapshot) ?? [] : [],
            Attributes=row.ProductId!=0 && row.AttributeSnapshotJson is { } attributes
                ? JsonSerializer.Deserialize<StoreSelectedAttribute[]>(attributes) ?? [] : []
        }).ToList();
        var details=await db.QuerySingleAsync<OrderCoupon>(new CommandDefinition("""
            SELECT r.CouponCode,o.DiscountAmount-COALESCE(p.Points,0)/100.0 DiscountAmount,o.StockPaymentDeadline,
                COALESCE(p.Points,0) PointsRedeemed,(d.OrderId IS NOT NULL) AS IsDownload,c.State AS CourierState,
                EXISTS(SELECT 1 FROM dbo.CleaningBooking b WHERE b.OrderId=o.Id OR b.ExtraOrderId=o.Id) AS IsCleaning,
                EXISTS(SELECT 1 FROM dbo.MovingBooking b WHERE b.OrderId=o.Id OR b.ChangeOrderId=o.Id) AS IsMoving,
                EXISTS(SELECT 1 FROM dbo.RepairOrder b WHERE b.OrderId=o.Id OR b.ChangeOrderId=o.Id) AS IsRepair,
                EXISTS(SELECT 1 FROM dbo.CrewOrder b WHERE b.OrderId=o.Id OR b.ExtraOrderId=o.Id) AS IsCrew,
                EXISTS(SELECT 1 FROM dbo.DocumentServiceOrder b WHERE b.OrderId=o.Id) AS IsDocumentService,
                EXISTS(SELECT 1 FROM dbo.ReferralPayment b WHERE b.OrderId=o.Id) AS IsReferral,
                EXISTS(SELECT 1 FROM dbo.EventRegistration b WHERE b.OrderId=o.Id) AS IsEventRegistration,
                EXISTS(SELECT 1 FROM dbo.OccasionOrder b WHERE b.OrderId=o.Id) AS IsOccasion,
                EXISTS(SELECT 1 FROM dbo.OccasionOrder b JOIN dbo.OccasionQuote q ON q.QuoteKey=b.QuoteKey
                    WHERE b.OrderId=o.Id AND q.ParentItemId IS NOT NULL) AS IsOccasionSupplement,
                COALESCE((SELECT q.Category FROM dbo.OccasionOrder b JOIN dbo.OccasionQuote q ON q.QuoteKey=b.QuoteKey
                 WHERE b.OrderId=o.Id AND q.Category IN ('G08','G09','G10','G11','S19','S20','S21','S23','S24','S26','S27','S29','S30','S31','S32')),
                (SELECT d.Category FROM dbo.DocumentServiceOrder b JOIN dbo.DocumentServiceQuote q ON q.QuoteKey=b.QuoteKey
                 JOIN dbo.DocumentServiceRequest d ON d.RequestKey=q.RequestKey WHERE b.OrderId=o.Id AND d.Category='S22'),
                (SELECT 'S28' FROM dbo.RepairOrder b JOIN dbo.RepairQuote q ON q.QuoteId=b.QuoteId
                 WHERE b.OrderId=o.Id AND q.InspectionDraftKey IS NOT NULL)) AS FulfillmentCategory
            FROM dbo.HostedCheckoutRequest r JOIN dbo.ShopOrder o ON o.Id=r.ShopOrderId
            LEFT JOIN dbo.OnlinePointRedemption p ON p.ShopOrderId=o.Id
            LEFT JOIN dbo.DownloadOrder d ON d.OrderId=o.Id
            LEFT JOIN dbo.CourierServiceOrder c ON c.OrderId=o.Id
            WHERE r.Subject=@subject AND r.RequestId=@id
            """,new{subject,id},tx,cancellationToken:ct));
        order=order with{Items=items,CouponCode=details.CouponCode,CouponDiscount=details.DiscountAmount,StockPaymentDeadline=details.StockPaymentDeadline,PointsRedeemed=details.PointsRedeemed,IsDownload=details.IsDownload,CourierState=details.CourierState,IsCleaning=details.IsCleaning,IsMoving=details.IsMoving,IsRepair=details.IsRepair,IsCrew=details.IsCrew,IsDocumentService=details.IsDocumentService,IsReferral=details.IsReferral,IsEventRegistration=details.IsEventRegistration,IsOccasion=details.IsOccasion,FulfillmentCategory=details.FulfillmentCategory,IsOccasionSupplement=details.IsOccasionSupplement};
        return await ReadPickupAsync(db,tx,order,id,ct);
    }
    public async Task<List<StoreOrder>> OrdersAsync(string subject,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var ids=await db.QueryAsync<Guid>(new CommandDefinition("SELECT RequestId FROM dbo.HostedCheckoutRequest WHERE Subject=@subject ORDER BY CreatedOnUtc DESC LIMIT 50",new{subject},tx,cancellationToken:ct));
        var result=new List<StoreOrder>();foreach(var id in ids)result.Add((await ReadOrderAsync(db,tx,subject,id,ct))!);
        await tx.CommitAsync(ct);return result;
    }
    internal async Task<StoreOrder> ReadPendingPaymentOrderAsync(string subject, Guid id, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var order = await ReadOrderAsync(db, tx, subject, id, ct);
        await tx.CommitAsync(ct);
        return order ?? throw new ShopRegistrationException("订单不存在。", 404);
    }

    internal async Task<Guid> GetPaymentShopKeyAsync(CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db,tx,ct));
        var key=await db.QuerySingleAsync<Guid>(new CommandDefinition(
            "SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1", transaction:tx,cancellationToken: ct));
        await tx.CommitAsync(ct);
        return key;
    }
    public async Task<StoreOrder> CancelAsync(string subject,Guid id,CancellationToken ct)
    {
        await using var db=await OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var writeState = await ShopOperationGate.EnsureWritableAsync(db,tx,ct);
        var order=await db.QuerySingleOrDefaultAsync<CancelOrder>(new CommandDefinition("""
            SELECT o.Id,o.ShopOrderKey,o.GlobalPersonId,o.OrderStatus::int,o.PaymentStatus::int
            FROM dbo.ShopOrder o JOIN dbo.HostedCheckoutRequest r ON r.ShopOrderId=o.Id
            WHERE r.Subject=@subject AND r.RequestId=@id FOR UPDATE OF o;
            """,new{subject,id},tx,cancellationToken:ct))??throw new ShopRegistrationException("订单不存在。",404);
        if(order.OrderStatus!=4)
        {
            ShopOperationGate.EnsureInventoryEnabled(writeState);
            if(order.OrderStatus!=1||order.PaymentStatus!=0)throw InvalidCancellation("该订单当前不能取消，请联系店主。");
            if (await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.OpeningOrderReview
                    WHERE ShopOrderId=@Id AND Decision IN ('Ignore','AlreadyShipped'))
                """, order, tx, cancellationToken:ct)))
                throw InvalidCancellation("该历史订单不能在此取消，请联系店主。");
            if (await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(
                    SELECT 1 FROM dbo.SalesDelivery d
                    JOIN dbo.SalesDeliveryItem i ON i.SalesDeliveryId=d.Id
                    WHERE d.ShopOrderId=@Id AND d.Status IN (1,2))
                """, order, tx, cancellationToken:ct)))
                throw InvalidCancellation("订单已发货，不能整单取消。");
            if (writeState.InventoryEnabled)
                await ReleaseOrderStockAsync(db,tx,order.Id,ct);
            else
                await RestoreStockAsync(db,tx,order.Id,ct);
            await ShopPos.RestoreOnlinePointsAsync(db,tx,order.Id,1,ct);
            if(order.GlobalPersonId is { } person)
                await ShopPos.RestoreClaimedCouponAsync(db,tx,order.Id,person,ct);
            await db.ExecuteAsync(new CommandDefinition(
                "UPDATE dbo.ShopOrder SET OrderStatus=4,UpdatedOnUtc=CURRENT_TIMESTAMP WHERE Id=@Id",
                order,tx,cancellationToken:ct));
            await ShopAuditWriter.WriteAsync(db,tx,"ShopOrder",order.ShopOrderKey,"Cancel",order.GlobalPersonId,
                new { order.OrderStatus }, new { OrderStatus = 4, InventoryEnabled = writeState.InventoryEnabled },ct);
        }
        var result=await ReadOrderAsync(db,tx,subject,id,ct);await tx.CommitAsync(ct);return result!;
    }
    private sealed record SaleProduct(int Id,Guid ProductKey,string Name,decimal Price,decimal StockQuantity,bool Published,bool Deleted,bool ChecksStock);
    private sealed record CartProduct(int ProductId,Guid ProductKey,string Name,decimal UnitPrice,int Quantity,
        int AvailableStock,bool Published,bool Deleted,bool KeyMatches,bool TrackInventory,bool AllowsCoupons,string? VariantJson,string AttributeIdsJson);
    private sealed record OrderItem(int ProductId,string ProductName,decimal UnitPrice,int Quantity,decimal Total,
        string? AttributeSnapshotJson,long OrderItemId,string? LocalTermsJson);
    private sealed record PriorRequest(string Subject,byte[] RequestHash,long ShopOrderId);
    private sealed record OrderCoupon(string? CouponCode,decimal DiscountAmount,DateTime? StockPaymentDeadline,long PointsRedeemed,bool IsDownload,string? CourierState,bool IsCleaning,bool IsMoving,bool IsRepair,bool IsCrew,bool IsDocumentService,bool IsReferral,bool IsEventRegistration,bool IsOccasion,bool IsOccasionSupplement,string? FulfillmentCategory);
    private sealed record CartShop(string DefaultCurrencyCode,bool InventoryEnabled);
    private sealed record CancelOrder(long Id,Guid ShopOrderKey,Guid? GlobalPersonId,int OrderStatus,int PaymentStatus);
}
