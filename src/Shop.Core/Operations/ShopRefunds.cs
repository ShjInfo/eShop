using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

internal static class ShopRefunds
{
    private const string Operation = "PlatformRefund";
    private static readonly Guid SystemRefundActor = new("63ce4f5b-ec64-47d5-a313-b58e53f31b9d");
    private const string RefundColumns = """
        RefundKey,ShopOrderId OrderId,SalesReturnId,Amount,ReceivableAmount,PrepaidAmount,FundTransactionId,OccurredOnUtc
        """;

    internal static async Task<ShopRefundResult> ApplyAsync(NpgsqlConnection db, ShopRefundConfirmation request,
        CancellationToken ct, PaymentWebhookEnvelope? envelope = null)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        var mode = await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        if (await PaymentWebhookReplay.ClaimAsync<ShopRefundResult>(db, tx, envelope, ct) is { } replay)
        {
            await tx.CommitAsync(ct);
            return replay;
        }
        if (!await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.ShopInstance WHERE Id=1 AND ShopInstanceKey=@ShopKey)
            """, request, tx, ct)))
            throw Conflict("退款目标店铺不匹配。", "refund_shop_mismatch");

        var occurred = Timestamp(request.OccurredOnUtc);
        var paidOn = Timestamp(request.PaidOnUtc);
        var key = request.RefundKey.ToString("D");
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.ShopKey, request.PlatformShopOrderKey, request.ReturnKey, request.CurrencyCode, request.Status,
            Amount = request.Amount.ToString("G29", CultureInfo.InvariantCulture),
            PaidAmount = request.PaidAmount.ToString("G29", CultureInfo.InvariantCulture), paidOn, occurred
        })));
        var claim = new { operation = Operation, key, fingerprint };
        if (await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash) VALUES(@operation,@key,@fingerprint)
            ON CONFLICT(Operation,RequestKey) DO NOTHING
            """, claim, tx, ct)) == 0)
        {
            var previous = await db.QuerySingleAsync<RequestRow>(Cmd("""
                SELECT RequestHash,ResultJson::text ResultJson FROM dbo.ShopOperationRequest
                WHERE Operation=@operation AND RequestKey=@key
                """, claim, tx, ct));
            if (previous.RequestHash != fingerprint)
                throw Conflict("退款键已用于不同的确认。", "duplicate_request");
            var result = JsonSerializer.Deserialize<ShopRefundResult>(previous.ResultJson)!;
            await PaymentWebhookReplay.SaveAsync(db, tx, envelope, result, ct);
            await tx.CommitAsync(ct);
            return result;
        }

        var order = await db.QuerySingleOrDefaultAsync<OrderRow>(Cmd("""
            SELECT Id,CurrencyCode,PayableAmount,ConfirmedPaidAmount,RefundedAmount,PrepaidAmount,PaidOnUtc,
                   OrderStatus::int OrderStatus,(DeliveryStatus<>0 OR FulfillmentStatus<>0 OR EXISTS(
                       SELECT 1 FROM dbo.SalesDelivery WHERE ShopOrderId=o.Id AND Status IN (1,2)
                   )) HasDelivery
            FROM dbo.ShopOrder o WHERE PlatformShopOrderKey=@PlatformShopOrderKey FOR UPDATE OF o
            """, request, tx, ct)) ?? throw NotFound();
        var mirrored = await MirroredPaidAsync(db, tx, request.PlatformShopOrderKey, ct);
        if (order.CurrencyCode != request.CurrencyCode || request.PaidAmount > order.PayableAmount
            || (mirrored > 0 && mirrored != request.PaidAmount)
            || (order.PaidOnUtc is not null && (order.ConfirmedPaidAmount != request.PaidAmount || order.PaidOnUtc != paidOn)))
            throw Conflict("原支付金额、时间或币种与订单不匹配。", "refund_payment_mismatch");
        var totalRefunded = order.RefundedAmount + request.Amount;
        if (totalRefunded > request.PaidAmount)
            throw Conflict("累计退款超过已支付金额。", "refund_exceeds_paid");

        if (await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS (SELECT 1 FROM dbo.DownloadOrder d WHERE d.OrderId=@orderId
                    AND NOT ((d.RefundKey IS NOT NULL AND d.RefundKey=@RefundKey AND d.RefundAmount=@Amount)
                        OR (@late AND EXISTS (SELECT 1 FROM dbo.OnlineStockPayment p
                            WHERE p.ShopOrderId=d.OrderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount))))
                """, new { orderId = order.Id, request.RefundKey, request.Amount,
                late = order.OrderStatus == 4 && order.PaidOnUtc is null && request.Amount == request.PaidAmount }, tx, ct)))
            throw Conflict("下载退款未匹配已批准申请或过期到账记录。", "download_refund_mismatch");

        if (await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS(SELECT 1 FROM dbo.CourierServiceOrder c WHERE c.OrderId=@Id AND NOT (
                    (c.State IN ('Returned','CanceledBeforePickup') AND c.RefundKey IS NOT NULL AND c.RefundKey=@RefundKey
                        AND @ReturnKey::uuid IS NULL AND @Amount=@PayableAmount)
                    OR (@late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                        WHERE p.ShopOrderId=c.OrderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount))))
                """,new{order.Id,order.PayableAmount,request.RefundKey,request.ReturnKey,request.Amount,
                    late=order.OrderStatus==4 && order.PaidOnUtc is null && request.Amount==request.PaidAmount},tx,ct)))
            throw Conflict("跑腿退款必须匹配取消或已退件的审批，或过期到账记录。","courier_refund_mismatch");

        var cleaning = await db.QuerySingleOrDefaultAsync<ApprovedServiceRefund>(Cmd("""
            SELECT b.OrderId AS BookingId,r.RefundKey,r.Amount,r.RequestedAt FROM dbo.CleaningBooking b
            LEFT JOIN dbo.CleaningRefund r ON r.BookingOrderId=b.OrderId AND r.OrderId=@Id AND r.AppliedAt IS NULL
            WHERE b.OrderId=@Id OR b.ExtraOrderId=@Id
            """,order,tx,ct));
        var cleaningApproved = cleaning is not null && cleaning.RefundKey==request.RefundKey && cleaning.Amount==request.Amount
            && cleaning.RequestedAt<=occurred && request.ReturnKey is null && order.PaidOnUtc is not null
            && order.OrderStatus==2 && mode.InventoryEnabled && request.Amount<=order.PrepaidAmount;
        if(cleaning is not null && !cleaningApproved && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT @late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                WHERE p.ShopOrderId=@orderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount)
            """,new{orderId=order.Id,request.Amount,late=order.OrderStatus==4 && order.PaidOnUtc is null
                && request.Amount==request.PaidAmount && request.ReturnKey is null},tx,ct)))
            throw Conflict("保洁退款须与原套餐的已批准差额或过期到账记录一致。","cleaning_refund_mismatch");
        if(cleaningApproved)
            await db.ExecuteScalarAsync<long>(Cmd("""
                SELECT OrderId FROM dbo.CleaningBooking WHERE OrderId=@BookingId FOR UPDATE
                """,cleaning,tx,ct));

        var moving = await db.QuerySingleOrDefaultAsync<ApprovedServiceRefund>(Cmd("""
            SELECT b.OrderId AS BookingId,r.RefundKey,r.Amount,r.RequestedAt FROM dbo.MovingBooking b
            LEFT JOIN dbo.MovingRefund r ON r.BookingOrderId=b.OrderId AND r.OrderId=@Id AND r.AppliedAt IS NULL
            WHERE b.OrderId=@Id OR b.ChangeOrderId=@Id
            """,order,tx,ct));
        var movingApproved = moving is not null && moving.RefundKey==request.RefundKey && moving.Amount==request.Amount
            && moving.RequestedAt<=occurred && request.ReturnKey is null && order.PaidOnUtc is not null
            && order.OrderStatus==2 && mode.InventoryEnabled && request.Amount<=order.PrepaidAmount;
        if(moving is not null && !movingApproved && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT @late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                WHERE p.ShopOrderId=@orderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount)
            """,new{orderId=order.Id,request.Amount,late=order.OrderStatus==4 && order.PaidOnUtc is null
                && request.Amount==request.PaidAmount && request.ReturnKey is null},tx,ct)))
            throw Conflict("搬运退款须与该单已批准差额或过期到账记录一致。","moving_refund_mismatch");

        if(movingApproved)
            await db.ExecuteScalarAsync<long>(Cmd("""
                SELECT OrderId FROM dbo.MovingBooking WHERE OrderId=@BookingId FOR UPDATE
                """,moving,tx,ct));

        var repair = await db.QuerySingleOrDefaultAsync<ApprovedServiceRefund>(Cmd("""
            SELECT b.OrderId AS BookingId,r.RefundKey,r.Amount,r.RequestedAt FROM dbo.RepairOrder b
            LEFT JOIN dbo.RepairRefund r ON r.BookingOrderId=b.OrderId AND r.OrderId=@Id AND r.AppliedAt IS NULL
            WHERE b.OrderId=@Id OR b.ChangeOrderId=@Id
            """,order,tx,ct));
        var repairApproved = repair is not null && repair.RefundKey==request.RefundKey && repair.Amount==request.Amount
            && repair.RequestedAt<=occurred && request.ReturnKey is null && order.PaidOnUtc is not null
            && order.OrderStatus==2 && mode.InventoryEnabled && request.Amount<=order.PrepaidAmount;
        if(repair is not null && !repairApproved && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT @late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                WHERE p.ShopOrderId=@orderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount)
            """,new{orderId=order.Id,request.Amount,late=order.OrderStatus==4 && order.PaidOnUtc is null
                && request.Amount==request.PaidAmount && request.ReturnKey is null},tx,ct)))
            throw Conflict("上门安装退款须与该单已批准差额或过期到账记录一致。","repair_refund_mismatch");
        if(repairApproved)
            await db.ExecuteScalarAsync<long>(Cmd("""
                SELECT OrderId FROM dbo.RepairOrder WHERE OrderId=@BookingId FOR UPDATE
                """,repair,tx,ct));

        var crew = await db.QuerySingleOrDefaultAsync<ApprovedServiceRefund>(Cmd("""
            SELECT b.OrderId AS BookingId,r.RefundKey,r.Amount,r.RequestedAt FROM dbo.CrewOrder b
            LEFT JOIN dbo.CrewRefund r ON r.BookingOrderId=b.OrderId AND r.OrderId=@Id AND r.AppliedAt IS NULL
            WHERE b.OrderId=@Id OR b.ExtraOrderId=@Id
            """,order,tx,ct));
        var crewApproved = crew is not null && crew.RefundKey==request.RefundKey && crew.Amount==request.Amount
            && crew.RequestedAt<=occurred && request.ReturnKey is null && order.PaidOnUtc is not null
            && order.OrderStatus==2 && mode.InventoryEnabled && request.Amount<=order.PrepaidAmount;
        if(crew is not null && !crewApproved && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT @late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                WHERE p.ShopOrderId=@orderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount)
            """,new{orderId=order.Id,request.Amount,late=order.OrderStatus==4 && order.PaidOnUtc is null
                && request.Amount==request.PaidAmount && request.ReturnKey is null},tx,ct)))
            throw Conflict("用工退款须与已确认的工时差额或过期到账记录一致。","crew_refund_mismatch");
        if(crewApproved)
            await db.ExecuteScalarAsync<long>(Cmd("""
                SELECT OrderId FROM dbo.CrewOrder WHERE OrderId=@BookingId FOR UPDATE
                """,crew,tx,ct));

        var document = await db.QuerySingleOrDefaultAsync<ApprovedServiceRefund>(Cmd("""
            SELECT b.OrderId AS BookingId,r.RefundKey,r.Amount,r.RequestedAt FROM dbo.DocumentServiceOrder b
            LEFT JOIN dbo.DocumentServiceRefund r ON r.OrderId=b.OrderId AND r.AppliedAt IS NULL WHERE b.OrderId=@Id
            """,order,tx,ct));
        var documentApproved = document is not null && document.RefundKey==request.RefundKey && document.Amount==request.Amount
            && document.RequestedAt<=occurred && request.ReturnKey is null && order.PaidOnUtc is not null
            && order.OrderStatus==2 && mode.InventoryEnabled && request.Amount<=order.PrepaidAmount;
        if(document is not null && !documentApproved && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT @late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                WHERE p.ShopOrderId=@orderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount)
            """,new{orderId=order.Id,request.Amount,late=order.OrderStatus==4 && order.PaidOnUtc is null
                && request.Amount==request.PaidAmount && request.ReturnKey is null},tx,ct)))
            throw Conflict("文件服务退款须与已核准的成果差额或过期到账记录一致。","document_service_refund_mismatch");

        var referral = await db.QuerySingleOrDefaultAsync<ApprovedServiceRefund>(Cmd("""
            SELECT b.OrderId AS BookingId,r.RefundKey,r.Amount,r.RequestedAt FROM dbo.ReferralPayment b
            LEFT JOIN dbo.ReferralRefund r ON r.OrderId=b.OrderId AND r.AppliedAt IS NULL WHERE b.OrderId=@Id
            """,order,tx,ct));
        var referralApproved = referral is not null && referral.RefundKey==request.RefundKey && referral.Amount==request.Amount
            && referral.RequestedAt<=occurred && request.ReturnKey is null && order.PaidOnUtc is not null
            && order.OrderStatus==2 && mode.InventoryEnabled && request.Amount<=order.PrepaidAmount;
        if(referral is not null && !referralApproved && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT @late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                WHERE p.ShopOrderId=@orderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount)
            """,new{orderId=order.Id,request.Amount,late=order.OrderStatus==4 && order.PaidOnUtc is null
                && request.Amount==request.PaidAmount && request.ReturnKey is null},tx,ct)))
            throw Conflict("引荐费用退款须与本笔付款的争议决定或过期到账记录一致。","referral_refund_mismatch");

        var eventRegistration=await db.QuerySingleOrDefaultAsync<ApprovedServiceRefund>(Cmd("""
            SELECT b.OrderId AS BookingId,r.RefundKey,r.Amount,r.RequestedAt FROM dbo.EventRegistration b
            LEFT JOIN dbo.EventRegistrationRefund r ON r.OrderId=b.OrderId AND r.AppliedAt IS NULL WHERE b.OrderId=@Id
            """,order,tx,ct));
        var eventApproved=eventRegistration is not null && eventRegistration.RefundKey==request.RefundKey
            && eventRegistration.Amount==request.Amount && eventRegistration.RequestedAt<=occurred && request.ReturnKey is null
            && order.PaidOnUtc is not null && order.OrderStatus==2 && mode.InventoryEnabled && request.Amount<=order.PrepaidAmount;
        if(eventRegistration is not null && !eventApproved && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT @late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                WHERE p.ShopOrderId=@orderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount)
            """,new{orderId=order.Id,request.Amount,late=order.OrderStatus==4 && order.PaidOnUtc is null
                && request.Amount==request.PaidAmount && request.ReturnKey is null},tx,ct)))
            throw Conflict("活动退款须与本笔付款的退票决定或过期到账记录一致。","event_registration_refund_mismatch");

        var occasion=await db.QuerySingleOrDefaultAsync<ApprovedServiceRefund>(Cmd("""
            SELECT b.OrderId AS BookingId,r.RefundKey,r.Amount,r.RequestedAt FROM dbo.OccasionOrder b
            LEFT JOIN dbo.OccasionRefund r ON r.OrderId=b.OrderId AND r.AppliedAt IS NULL WHERE b.OrderId=@Id
            """,order,tx,ct));
        var occasionApproved=occasion is not null && occasion.RefundKey==request.RefundKey && occasion.Amount==request.Amount
            && occasion.RequestedAt<=occurred && request.ReturnKey is null && order.PaidOnUtc is not null
            && order.OrderStatus==2 && mode.InventoryEnabled && request.Amount<=order.PrepaidAmount;
        if(occasion is not null && !occasionApproved && !await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT @late AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p
                WHERE p.ShopOrderId=@orderId AND p.Status='RefundRequired' AND p.PaidAmount=@Amount)
            """,new{orderId=order.Id,request.Amount,late=order.OrderStatus==4 && order.PaidOnUtc is null
                && request.Amount==request.PaidAmount && request.ReturnKey is null},tx,ct)))
            throw Conflict("礼艺退款须与本笔付款的履约差额或过期到账记录一致。","occasion_refund_mismatch");

        var undelivered = await db.QuerySingleOrDefaultAsync<UndeliveredRefund>(Cmd("""
            SELECT RefundKey,Amount,RequestedOnUtc FROM dbo.UndeliveredRefund WHERE OrderId=@Id AND AppliedOnUtc IS NULL
            """, order, tx, ct));
        if (undelivered is not null && (undelivered.RefundKey != request.RefundKey || undelivered.Amount != request.Amount
                || request.ReturnKey.HasValue || occurred < undelivered.RequestedOnUtc || order.PaidOnUtc is null
                || order.OrderStatus != 2 || !mode.InventoryEnabled || request.Amount > order.PrepaidAmount))
            throw Conflict("退款金额、凭据或款项状态与未交付退款申请不符。", "undelivered_refund_mismatch");

        var approvedReturn = await db.QuerySingleOrDefaultAsync<ApprovedReturnRefund>(Cmd("""
            SELECT h.RefundKey,h.Amount,h.RequestedOnUtc,r.ReturnKey FROM dbo.HostedReturnRefund h
            JOIN dbo.SalesReturn r ON r.Id=h.ReturnId WHERE h.OrderId=@Id AND h.AppliedOnUtc IS NULL
            """, order, tx, ct));
        if (approvedReturn is not null && (approvedReturn.RefundKey != request.RefundKey || approvedReturn.ReturnKey != request.ReturnKey
                || approvedReturn.Amount != request.Amount || occurred < approvedReturn.RequestedOnUtc || order.PaidOnUtc is null))
            throw Conflict("退款必须与已批准的原退货单及金额一致。", "approved_return_refund_mismatch");

        ReturnRow? saleReturn = null;
        if (request.ReturnKey is not null)
        {
            saleReturn = await db.QuerySingleOrDefaultAsync<ReturnRow>(Cmd("""
                SELECT Id,RefundedAmount FROM dbo.SalesReturn
                WHERE ReturnKey=@ReturnKey AND ShopOrderId=@orderId AND Status=1 FOR UPDATE
                """, new { request.ReturnKey, orderId = order.Id }, tx, ct))
                ?? throw Conflict("退款与已过账的本订单退货单不匹配。", "refund_return_mismatch");
        }
        else if (order.HasDelivery && undelivered is null && !cleaningApproved && !movingApproved && !repairApproved && !crewApproved && !documentApproved && !referralApproved && !eventApproved && !occasionApproved)
        {
            throw Conflict("已发货订单退款须关联已过账退货单。", "refund_return_required");
        }

        var gross = await DeliveryAmountAsync(db, tx, order.Id, ct);
        var returnLimit = saleReturn is null ? 0m : await ReturnAmountAsync(db, tx, order.Id, saleReturn.Id, ct);
        if (saleReturn is not null && saleReturn.RefundedAmount + request.Amount > returnLimit)
            throw Conflict("累计退款超过该退货单金额。", "refund_exceeds_return");

        var previousReceivableRefund = await ReceivableRefundAsync(db, tx, order.Id, ct);
        var receivablePart = saleReturn is null ? 0m : request.Amount;
        if (previousReceivableRefund + receivablePart > gross)
            throw Conflict("退款超过已确认应收。", "refund_exceeds_receivable");

        // A full unshipped refund closes the order, reversing any payment-time stock deduction.
        var cancel = saleReturn is null && !order.HasDelivery && totalRefunded == order.PayableAmount && order.OrderStatus != 4;
        if (cancel)
        {
            if (order.OrderStatus is not (1 or 2) || !mode.InventoryEnabled)
                throw Conflict("请先按原订单流程取消未交割订单。", "refund_cancel_required");
            var reservations = await db.QueryAsync<Reservation>(Cmd("""
                SELECT Id,ProductId FROM dbo.InventoryReservation WHERE ShopOrderId=@id AND Status=0
                ORDER BY ProductId,WarehouseId,Id
                """, new { order.Id }, tx, ct));
            foreach (var reservation in reservations)
                await db.ExecuteAsync(Cmd("SELECT dbo.inventory_release(@Id,@ProductId,'cancel')", reservation, tx, ct));
            await ShopOnlineStock.RestoreUnshippedAsync(db, tx, order.Id, request.RefundKey, SystemRefundActor, ct);
        }
        if (undelivered is not null)
        {
            await ShopOnlineStock.RestoreUndeliveredAsync(db, tx, order.Id, request.RefundKey, SystemRefundActor, ct);
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.UndeliveredRefund SET AppliedOnUtc=@occurred WHERE RefundKey=@RefundKey;
                UPDATE dbo.ShopOrder o SET DeliveryStatus=2 WHERE o.Id=@orderId AND NOT EXISTS (
                    SELECT 1 FROM dbo.ShopOrderItem i WHERE i.ShopOrderId=o.Id AND i.Quantity>
                        COALESCE((SELECT sum(di.Quantity) FROM dbo.SalesDeliveryItem di JOIN dbo.SalesDelivery d
                            ON d.Id=di.SalesDeliveryId WHERE di.ShopOrderItemId=i.Id AND d.ShopOrderId=o.Id AND d.Status=1),0)
                        + COALESCE((SELECT sum(q.Quantity) FROM dbo.UndeliveredRefundQuantity q
                            WHERE q.OrderItemId=i.Id AND q.OrderId=o.Id AND q.Applied),0));
                """, new { request.RefundKey, occurred, orderId = order.Id }, tx, ct));
        }

        if (receivablePart > 0)
            await db.ExecuteAsync(Cmd(
                "SELECT ReceivableKey FROM dbo.AccountsReceivable WHERE ShopOrderId=@Id FOR UPDATE", order, tx, ct));
        var account = await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            SELECT Id FROM dbo.FundAccount WHERE Kind=2 AND IsDefault AND IsActive ORDER BY Id LIMIT 1
            """, null, tx, ct)) ?? throw Conflict("缺少启用的默认平台钱包。", "refund_account_required");
        var posting = await ShopFunds.PostRefundAsync(db, tx, SystemRefundActor, request.RefundKey, account, request.Amount, occurred, ct);
        var args = new
        {
            request.RefundKey, orderId = order.Id, salesReturnId = saleReturn?.Id, request.Amount, receivablePart,
            prepaidPart = request.Amount - receivablePart, fundId = posting.Id, occurred, request.PaidAmount,
            paidOn, totalRefunded, cancel, returnLimit, request.ReturnKey
        };
        var response = await db.QuerySingleAsync<ShopRefundResult>(Cmd("""
            INSERT INTO dbo.ShopRefund(RefundKey,ShopOrderId,SalesReturnId,Amount,ReceivableAmount,PrepaidAmount,FundTransactionId,OccurredOnUtc)
            VALUES(@RefundKey,@orderId,@salesReturnId,@Amount,@receivablePart,@prepaidPart,@fundId,@occurred)
            RETURNING
            """ + " " + RefundColumns, args, tx, ct));
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.SalesReturn SET RefundKey=COALESCE(RefundKey,@RefundKey),
                RefundedAmount=RefundedAmount+@Amount,RefundedOnUtc=GREATEST(RefundedOnUtc,@occurred),
                RefundStatus=CASE WHEN RefundedAmount+@Amount=@returnLimit THEN 2 ELSE 1 END
            WHERE Id=@salesReturnId;
            UPDATE dbo.ShopOrder SET PaidOnUtc=@paidOn,ConfirmedPaidAmount=@PaidAmount,RefundedAmount=@totalRefunded,
                PrepaidAmount=0,RefundStatus=CASE WHEN @totalRefunded=@PaidAmount THEN 2 ELSE 1 END,
                OrderStatus=CASE WHEN @cancel THEN 4 ELSE OrderStatus END,UpdatedOnUtc=CURRENT_TIMESTAMP,
                RowVersion=RowVersion+1
            WHERE Id=@orderId;
            """, args, tx, ct));
        if (approvedReturn is not null)
            await db.ExecuteAsync(Cmd("UPDATE dbo.HostedReturnRefund SET AppliedOnUtc=@occurred WHERE RefundKey=@RefundKey",
                args, tx, ct));
        if(cleaningApproved)
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.CleaningRefund SET AppliedAt=@occurred WHERE OrderId=@orderId AND RefundKey=@RefundKey;
                UPDATE dbo.CleaningBooking b SET State='Refunded' WHERE b.OrderId=@bookingId
                    AND NOT EXISTS(SELECT 1 FROM dbo.CleaningRefund WHERE BookingOrderId=b.OrderId AND AppliedAt IS NULL);
                UPDATE dbo.ShopOrder SET OrderStatus=6,DeliveryStatus=2,CompletedOnUtc=@occurred
                WHERE Id=@orderId AND NOT @cancel;
                """,new{args.orderId,args.RefundKey,args.occurred,args.cancel,bookingId=cleaning!.BookingId},tx,ct));
        if(movingApproved)
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.MovingRefund SET AppliedAt=@occurred WHERE OrderId=@orderId AND RefundKey=@RefundKey;
                UPDATE dbo.MovingBooking b SET State='Refunded' WHERE b.OrderId=@bookingId
                    AND NOT EXISTS(SELECT 1 FROM dbo.MovingRefund WHERE BookingOrderId=b.OrderId AND AppliedAt IS NULL);
                UPDATE dbo.ShopOrder SET OrderStatus=6,DeliveryStatus=2,CompletedOnUtc=@occurred
                WHERE Id=@orderId AND NOT @cancel;
                """,new{args.orderId,args.RefundKey,args.occurred,args.cancel,bookingId=moving!.BookingId},tx,ct));
        if(repairApproved)
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.RepairRefund SET AppliedAt=@occurred WHERE OrderId=@orderId AND RefundKey=@RefundKey;
                UPDATE dbo.RepairOrder b SET State='Refunded' WHERE b.OrderId=@bookingId
                    AND NOT EXISTS(SELECT 1 FROM dbo.RepairRefund WHERE BookingOrderId=b.OrderId AND AppliedAt IS NULL);
                UPDATE dbo.ShopOrder SET OrderStatus=6,DeliveryStatus=2,CompletedOnUtc=@occurred
                WHERE Id=@orderId AND NOT @cancel;
                """,new{args.orderId,args.RefundKey,args.occurred,args.cancel,bookingId=repair!.BookingId},tx,ct));
        if(crewApproved)
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.CrewRefund SET AppliedAt=@occurred WHERE OrderId=@orderId AND RefundKey=@RefundKey;
                UPDATE dbo.CrewOrder b SET State='Refunded' WHERE b.OrderId=@bookingId
                    AND NOT EXISTS(SELECT 1 FROM dbo.CrewRefund WHERE BookingOrderId=b.OrderId AND AppliedAt IS NULL);
                UPDATE dbo.ShopOrder SET OrderStatus=6,DeliveryStatus=2,CompletedOnUtc=@occurred
                WHERE Id=@orderId AND NOT @cancel;
                """,new{args.orderId,args.RefundKey,args.occurred,args.cancel,bookingId=crew!.BookingId},tx,ct));
        if(documentApproved)
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.DocumentServiceRefund SET AppliedAt=@occurred WHERE OrderId=@orderId AND RefundKey=@RefundKey;
                UPDATE dbo.DocumentServiceOrder SET State='Refunded' WHERE OrderId=@orderId;
                UPDATE dbo.DocumentServiceLineState SET FinalDisposition='Refunded'
                WHERE OrderId=@orderId AND FinalDisposition='RefundPending';
                UPDATE dbo.ShopOrder SET OrderStatus=6,DeliveryStatus=2,CompletedOnUtc=@occurred
                WHERE Id=@orderId AND NOT @cancel;
                """,args,tx,ct));
        if(occasionApproved)
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.OccasionRefund SET AppliedAt=@occurred WHERE OrderId=@orderId AND RefundKey=@RefundKey;
                UPDATE dbo.OccasionOrder SET State='Complete' WHERE OrderId=@orderId;
                UPDATE dbo.ShopOrder SET OrderStatus=6,DeliveryStatus=2,CompletedOnUtc=@occurred
                WHERE Id=@orderId AND NOT @cancel;
                """,args,tx,ct));
        if(eventApproved)
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.EventRegistrationRefund SET AppliedAt=@occurred WHERE OrderId=@orderId AND RefundKey=@RefundKey;
                UPDATE dbo.EventRegistration SET State=CASE WHEN @cancel THEN 'Cancelled' ELSE 'Complete' END WHERE OrderId=@orderId;
                UPDATE dbo.ShopOrder SET OrderStatus=6,DeliveryStatus=2,CompletedOnUtc=@occurred
                WHERE Id=@orderId AND NOT @cancel;
                """,args,tx,ct));
        if(referralApproved)
            await db.ExecuteAsync(Cmd("""
                UPDATE dbo.ReferralRefund SET AppliedAt=@occurred WHERE OrderId=@orderId AND RefundKey=@RefundKey;
                UPDATE dbo.ReferralPayment SET State='Refunded' WHERE OrderId=@orderId;
                UPDATE dbo.ShopOrder SET OrderStatus=6,DeliveryStatus=2,CompletedOnUtc=@occurred
                WHERE Id=@orderId AND NOT @cancel;
                """,args,tx,ct));
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.CourierServiceOrder SET State='Refunded' WHERE OrderId=@orderId AND RefundKey=@RefundKey
                AND State IN ('Returned','CanceledBeforePickup')
            """,args,tx,ct));
        await ShopOpenItems.ReverseRefundAllocationsAsync(db, tx, SystemRefundActor, request.RefundKey,
            order.Id, receivablePart, occurred, ct);
        await RefreshReceivableAsync(db, tx, order.Id, ct);
        await ShopPos.ReverseOnlinePointsAsync(db, tx, order.Id, request.RefundKey, order.RefundedAmount, totalRefunded, SystemRefundActor, ct);
        await ShopPos.RestoreOnlinePointsAsync(db, tx, order.Id, totalRefunded / request.PaidAmount, ct);
        if(totalRefunded==request.PaidAmount)
            await ShopPos.RestoreClaimedCouponAsync(db,tx,order.Id,SystemRefundActor,ct);
        await ShopPostingRules.RefundAsync(db, tx, SystemRefundActor, request.RefundKey, occurred, order.Id,
            receivablePart, request.Amount - receivablePart, ct);
        await ShopAuditWriter.WriteAsync(db, tx, "ShopRefund", request.RefundKey, "Post", SystemRefundActor, null,
            new { order.Id, request.ReturnKey, request.Amount, ReceivableAmount = receivablePart,
                PrepaidAmount = request.Amount - receivablePart, FundTransactionId = posting.Id, Cancelled = cancel,
                Undelivered = undelivered is not null }, ct);
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.ShopOperationRequest SET ResultJson=CAST(@json AS jsonb)
            WHERE Operation=@operation AND RequestKey=@key
            """, new { operation = Operation, key, json = JsonSerializer.Serialize(response) }, tx, ct));
        await PaymentWebhookReplay.SaveAsync(db, tx, envelope, response, ct);
        await tx.CommitAsync(ct);
        return response;
    }

    // The caller holds the order lock and commits this projection with the shipment or refund.
    internal static async Task RefreshReceivableAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, CancellationToken ct)
    {
        var order = await db.QuerySingleAsync<ReceivableOrder>(Cmd("""
            SELECT ShopOrderKey,PlatformShopOrderKey,CurrencyCode,PayableAmount,ConfirmedPaidAmount,RefundedAmount,PaidOnUtc
            FROM dbo.ShopOrder WHERE Id=@orderId
            """, new { orderId }, tx, ct));
        if (order.CurrencyCode != "CNY")
            return;
        var gross = await DeliveryAmountAsync(db, tx, orderId, ct);
        var refunded = await ReceivableRefundAsync(db, tx, orderId, ct);
        var paid = order.ConfirmedPaidAmount;
        if (order.PaidOnUtc is null)
        {
            var mirrored = await MirroredPaidAsync(db, tx, order.PlatformShopOrderKey, ct);
            if (mirrored > 0 && mirrored <= order.PayableAmount)
                paid = mirrored;
        }
        var paidNet = paid - order.RefundedAmount;
        var settled = Math.Min(gross - refunded, paidNet);
        if (gross > 0)
            await db.ExecuteAsync(Cmd("""
                INSERT INTO dbo.AccountsReceivable(SourceType,SourceId,ShopOrderId,Amount,RefundedAmount,SettledAmount,ProjectedSettledAmount,DueDate,Status)
                SELECT 'SalesOrder',@ShopOrderKey,@orderId,@gross,@refunded,0,@settled,
                    (min(DeliveredOnUtc) AT TIME ZONE 'UTC')::date,CASE WHEN @refunded=@gross THEN 3 WHEN @refunded>0 THEN 1 ELSE 0 END
                FROM dbo.SalesDelivery WHERE ShopOrderId=@orderId AND Status=1
                ON CONFLICT(ShopOrderId) DO UPDATE SET Amount=EXCLUDED.Amount,RefundedAmount=EXCLUDED.RefundedAmount,
                    ProjectedSettledAmount=EXCLUDED.ProjectedSettledAmount,
                    Status=CASE WHEN EXCLUDED.RefundedAmount>0 AND dbo.AccountsReceivable.SettledAmount+EXCLUDED.RefundedAmount>=EXCLUDED.Amount THEN 3
                        WHEN dbo.AccountsReceivable.SettledAmount+EXCLUDED.RefundedAmount>=EXCLUDED.Amount THEN 2
                        WHEN dbo.AccountsReceivable.SettledAmount>0 OR EXCLUDED.RefundedAmount>0 THEN 1 ELSE 0 END
                """, new { order.ShopOrderKey, orderId, gross, refunded, settled }, tx, ct));
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.ShopOrder SET ConfirmedPaidAmount=@paid,PrepaidAmount=@prepaid WHERE Id=@orderId
            """, new { orderId, paid, prepaid = paidNet - settled }, tx, ct));
    }

    internal static async Task<long> FindRefundOrderAsync(NpgsqlConnection db, Guid key, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<long?>(new CommandDefinition(
            "SELECT ShopOrderId FROM dbo.ShopRefund WHERE RefundKey=@key", new { key }, cancellationToken: ct))
        ?? throw NotFound();

    internal static async Task<ShopRefundAccount> ReadAsync(NpgsqlConnection db, long orderId, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var state = await db.QuerySingleOrDefaultAsync<AccountRow>(Cmd("""
            SELECT o.ConfirmedPaidAmount PaidAmount,o.RefundedAmount,o.PrepaidAmount,
                   COALESCE(a.Amount,0) ReceivableAmount,COALESCE(a.RefundedAmount,0) ReceivableRefunded,
                   COALESCE(a.ProjectedSettledAmount,0) ReceivableSettled
            FROM dbo.ShopOrder o LEFT JOIN dbo.AccountsReceivable a ON a.ShopOrderId=o.Id WHERE o.Id=@orderId
            """, new { orderId }, tx, ct)) ?? throw NotFound();
        var refunds = await db.QueryAsync<ShopRefundResult>(Cmd("SELECT " + RefundColumns
            + " FROM dbo.ShopRefund WHERE ShopOrderId=@orderId ORDER BY OccurredOnUtc,RefundKey", new { orderId }, tx, ct));
        await tx.CommitAsync(ct);
        return new(orderId, state.PaidAmount, state.RefundedAmount, state.PrepaidAmount, state.ReceivableAmount,
            state.ReceivableRefunded, state.ReceivableSettled, refunds.ToArray());
    }

    private static Task<decimal> DeliveryAmountAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, CancellationToken ct) =>
        db.ExecuteScalarAsync<decimal>(Cmd("""
            SELECT CASE WHEN bool_and(i.NetPaidAllocation IS NOT NULL)
                THEN COALESCE((SELECT sum(e.Revenue) FROM dbo.shop_gross_profit_events(o.Id) e WHERE e.EventKind='Delivery'),0)
                ELSE COALESCE(round(o.PayableAmount * sum(i.LineTotal * COALESCE(d.Quantity,0) / i.Quantity)
                    / NULLIF(sum(i.LineTotal),0),4),0) END
            FROM dbo.ShopOrder o JOIN dbo.ShopOrderItem i ON i.ShopOrderId=o.Id
            LEFT JOIN LATERAL (
                SELECT sum(di.Quantity) Quantity FROM dbo.SalesDeliveryItem di
                JOIN dbo.SalesDelivery h ON h.Id=di.SalesDeliveryId
                WHERE di.ShopOrderItemId=i.Id AND h.ShopOrderId=o.Id AND h.Status=1
            ) d ON true
            WHERE o.Id=@orderId GROUP BY o.Id
            """, new { orderId }, tx, ct));

    internal static Task<decimal> ReturnAmountAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, long returnId, CancellationToken ct) =>
        db.ExecuteScalarAsync<decimal>(Cmd("""
            SELECT CASE WHEN bool_and(i.NetPaidAllocation IS NOT NULL)
                THEN COALESCE((SELECT -sum(e.Revenue) FROM dbo.shop_gross_profit_events(o.Id) e WHERE e.EventKind='Return'
                    AND e.EventKey=(SELECT ReturnKey FROM dbo.SalesReturn WHERE Id=@returnId)),0)
                ELSE COALESCE(round(sum(i.LineTotal * r.Quantity/i.Quantity) *
                LEAST(1,o.PayableAmount / NULLIF((SELECT sum(LineTotal) FROM dbo.ShopOrderItem WHERE ShopOrderId=o.Id),0)),4),0)
                END
            FROM dbo.SalesReturnItem r JOIN dbo.ShopOrderItem i ON i.Id=r.ShopOrderItemId
            JOIN dbo.ShopOrder o ON o.Id=i.ShopOrderId WHERE r.SalesReturnId=@returnId AND o.Id=@orderId
            GROUP BY o.Id
            """, new { orderId, returnId }, tx, ct));

    private static Task<decimal> ReceivableRefundAsync(NpgsqlConnection db, NpgsqlTransaction tx, long orderId, CancellationToken ct) =>
        db.ExecuteScalarAsync<decimal>(Cmd("SELECT COALESCE(sum(ReceivableAmount),0) FROM dbo.ShopRefund WHERE ShopOrderId=@orderId",
            new { orderId }, tx, ct));

    private static Task<decimal> MirroredPaidAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid orderKey, CancellationToken ct) =>
        db.ExecuteScalarAsync<decimal>(Cmd("""
            SELECT COALESCE(sum(Amount),0) FROM dbo.PaymentAllocationMirror
            WHERE PlatformShopOrderKey=@orderKey AND CurrencyCode='CNY' AND PaymentStatus=30
            """, new { orderKey }, tx, ct));

    private static DateTime Timestamp(DateTimeOffset value) => new(value.UtcTicks - value.UtcTicks % 10, DateTimeKind.Utc);
    private static CommandDefinition Cmd(string sql, object? args, NpgsqlTransaction tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);
    private static ShopOperationException Conflict(string detail, string type) => new(detail, 409, type);
    private static ShopOperationException NotFound() => new("订单不存在。", 404, "not_found");

    private sealed record RequestRow(string RequestHash, string ResultJson);
    private sealed record OrderRow(long Id, string CurrencyCode, decimal PayableAmount,
        decimal ConfirmedPaidAmount, decimal RefundedAmount, decimal PrepaidAmount, DateTime? PaidOnUtc, int OrderStatus, bool HasDelivery);
    private sealed record UndeliveredRefund(Guid RefundKey, decimal Amount, DateTime RequestedOnUtc);
    private sealed record ApprovedReturnRefund(Guid RefundKey, decimal Amount, DateTime RequestedOnUtc, Guid ReturnKey);
    private sealed record ApprovedServiceRefund(long BookingId,Guid? RefundKey,decimal? Amount,DateTime? RequestedAt);
    private sealed record ReturnRow(long Id, decimal RefundedAmount);
    private sealed record Reservation(long Id, long ProductId);
    private sealed record ReceivableOrder(Guid ShopOrderKey, Guid PlatformShopOrderKey, string CurrencyCode,
        decimal PayableAmount, decimal ConfirmedPaidAmount, decimal RefundedAmount, DateTime? PaidOnUtc);
    private sealed record AccountRow(decimal PaidAmount, decimal RefundedAmount, decimal PrepaidAmount,
        decimal ReceivableAmount, decimal ReceivableRefunded, decimal ReceivableSettled);
}
