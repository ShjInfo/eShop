using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using eShop.Shop.API;
using eShop.StoreCommerce;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record DownloadOfferInput(Guid? ReplacesVersion, string Category, string Name, decimal UnitPrice,
    string FileName, byte[] Body, string LicenseTerms, string? PlatformName, int DownloadDays, int DownloadLimit);
internal sealed record DownloadOffer(Guid OfferId, Guid VersionId, string Category, string Name, decimal UnitPrice,
    string FileName, string FileDigest, string LicenseTerms, string? PlatformName, int DownloadDays, int DownloadLimit);
internal sealed record DownloadCheckoutInput(Guid RequestId, Guid VersionId, decimal ExpectedTotal, string CurrencyCode);
internal sealed record DownloadFileResult(Guid AccessId, string Name, byte[] Body);
internal sealed record DownloadRefundResult(Guid RefundKey, decimal Amount);
internal sealed record DownloadOrderTerms(Guid VersionId, string FileName, string FileDigest, string LicenseTerms,
    string? PlatformName, int DownloadDays, int DownloadLimit, int DownloadCount);

public sealed partial class HostedShopCommerce
{
    private const string OfferColumns = """
        OfferId,VersionId,Category,Name,UnitPrice,FileName,FileDigest,LicenseTerms,PlatformName,DownloadDays,DownloadLimit
        """;

    internal async Task<DownloadOffer> PublishDownloadAsync(Guid actor, DownloadOfferInput input, CancellationToken ct)
    {
        var name = DownloadText(input.Name, 160);
        var license = DownloadText(input.LicenseTerms, 1500);
        var fileName = DownloadText(input.FileName, 160);
        var platform = input.PlatformName is null ? null : DownloadText(input.PlatformName, 80);
        if (input.Category is not ("template" or "learning" or "design" or "software")
            || input.UnitPrice <= 0 || input.UnitPrice >= 1_000_000m || decimal.Round(input.UnitPrice, 2) != input.UnitPrice
            || input.DownloadDays is < 1 or > 365 || input.DownloadLimit is < 1 or > 100
            || fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains(':')
            || input.Body is not { Length: > 0 and <= 2097152 }
            || (input.Category == "software" ? platform is not ("Windows" or "macOS" or "Linux" or "跨平台") : platform is not null))
            throw new ShopRegistrationException("请核对下载类目、文件、许可、价格和下载期限。", 400);
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var allowedFormat = input.Category switch
        {
            "template" => extension is ".csv" or ".xlsx" or ".docx" or ".pdf",
            "learning" => extension is ".txt" or ".pdf" or ".zip",
            "design" => extension is ".zip" or ".png" or ".pdf",
            _ => extension == ".zip"
        };
        if (!allowedFormat || !DownloadFormatMatches(extension, input.Body))
            throw new ShopRegistrationException("文件内容或格式与拟发布的类目不匹配。", 400);

        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var versionId = Guid.NewGuid();
        var offerId = Guid.NewGuid();
        if (input.ReplacesVersion is { } previous)
        {
            offerId = await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                UPDATE dbo.DownloadOfferVersion SET Published=false
                WHERE VersionId=@previous AND Published AND Category=@Category RETURNING OfferId
                """, new { previous, input.Category }, tx, cancellationToken: ct))
                ?? throw new ShopRegistrationException("原版本已变化，请重新核对。", 409);
        }
        var fileDigest = Convert.ToHexStringLower(SHA256.HashData(input.Body));
        var offer = await db.QuerySingleAsync<DownloadOffer>(new CommandDefinition($"""
            INSERT INTO dbo.DownloadOfferVersion(VersionId,OfferId,Category,Name,UnitPrice,FileName,FileDigest,
                Body,LicenseTerms,PlatformName,DownloadDays,DownloadLimit,Published)
            VALUES(@versionId,@offerId,@Category,@name,@UnitPrice,@fileName,@fileDigest,@Body,@license,@platform,
                @DownloadDays,@DownloadLimit,true) RETURNING {OfferColumns}
            """, new { versionId, offerId, input.Category, name, input.UnitPrice, fileName, fileDigest, input.Body,
                license, platform, input.DownloadDays, input.DownloadLimit }, tx, cancellationToken: ct));
        await ShopAuditWriter.WriteAsync(db, tx, "DownloadOffer", versionId, "Publish", actor, null,
            new { offerId, input.ReplacesVersion, input.Category, fileDigest, input.UnitPrice }, ct);
        await tx.CommitAsync(ct);
        return offer;
    }

    internal async Task<DownloadOffer?> ReadDownloadOfferAsync(Guid offerId, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<DownloadOffer>(new CommandDefinition($"""
            SELECT {OfferColumns} FROM dbo.DownloadOfferVersion WHERE OfferId=@offerId AND Published
            """, new { offerId }, cancellationToken: ct));
    }

    internal async Task<StoreOrder> CheckoutDownloadAsync(string subject, Guid buyer, Guid offerId, DownloadCheckoutInput input,
        CancellationToken ct)
    {
        if (input.RequestId == Guid.Empty || input.VersionId == Guid.Empty || input.ExpectedTotal <= 0)
            throw new ShopRegistrationException("请选择商品版本并确认金额。", 400);
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Kind = "download", buyer, offerId, input }));
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        await db.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@RequestId AS text),751028905))",
            input, tx, cancellationToken: ct));
        var prior = await db.QuerySingleOrDefaultAsync<PriorRequest>(new CommandDefinition("""
            SELECT Subject,RequestHash,ShopOrderId FROM dbo.HostedCheckoutRequest WHERE RequestId=@RequestId
            """, input, tx, cancellationToken: ct));
        if (prior is not null)
        {
            if (prior.Subject != subject || !CryptographicOperations.FixedTimeEquals(prior.RequestHash, hash))
                throw new ShopRegistrationException("本次提交标识已用于不同的订单。", 409);
        }
        else
        {
            var offer = await db.QuerySingleOrDefaultAsync<DownloadOffer>(new CommandDefinition($"""
                SELECT {OfferColumns} FROM dbo.DownloadOfferVersion WHERE OfferId=@offerId AND VersionId=@VersionId
                AND Published FOR SHARE
                """, new { offerId, input.VersionId }, tx, cancellationToken: ct))
                ?? throw new ShopRegistrationException("商品版本已变化，请重新确认。", 409);
            var currency = await db.ExecuteScalarAsync<string>(new CommandDefinition("""
                SELECT DefaultCurrencyCode FROM dbo.ShopInstance WHERE Id=1 AND IsActive
                """, transaction: tx, cancellationToken: ct));
            if (offer.UnitPrice != input.ExpectedTotal || currency != input.CurrencyCode)
                throw new ShopRegistrationException("成交金额或币种已变化，请重新确认。", 409);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.Customer(GlobalPersonId) VALUES(@buyer) ON CONFLICT (GlobalPersonId) DO NOTHING
                """, new { buyer }, tx, cancellationToken: ct));
            var orderId = await db.ExecuteScalarAsync<long?>(new CommandDefinition("""
                INSERT INTO dbo.ShopOrder(ShopOrderKey,PlatformOrderGroupKey,PlatformShopOrderKey,CustomerId,GlobalPersonId,
                    OrderNumber,CurrencyCode,Subtotal,PayableAmount,OrderStatus,PaymentStatus,ShippingAddressJson,StockPaymentDeadline)
                SELECT @RequestId,@RequestId,@RequestId,c.Id,@buyer,@number,@currency,@price,@price,1,0,'{}',
                    clock_timestamp()+interval '15 minutes' FROM dbo.Customer c WHERE c.GlobalPersonId=@buyer AND c.Status=1 RETURNING Id
                """, new { input.RequestId, buyer, number = "D" + input.RequestId.ToString("N").ToUpperInvariant(), currency,
                    price = offer.UnitPrice }, tx, cancellationToken: ct))
                ?? throw new ShopRegistrationException("当前客户不能在本店下单。", 403);
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductKey,ProductName,UnitPrice,Quantity,LineTotal,TrackInventorySnapshot)
                VALUES(@orderId,@offerId,@Name,@UnitPrice,1,@UnitPrice,false);
                INSERT INTO dbo.DownloadOrder(OrderId,VersionId) VALUES(@orderId,@VersionId);
                INSERT INTO dbo.HostedCheckoutRequest(RequestId,Subject,RequestHash,ShopOrderId) VALUES(@RequestId,@subject,@hash,@orderId)
                """, new { orderId, offerId, offer.Name, offer.UnitPrice, offer.VersionId, input.RequestId, subject, hash },
                tx, cancellationToken: ct));
            await ShopAuditWriter.WriteAsync(db, tx, "ShopOrder", input.RequestId, "DownloadCheckout", buyer, null,
                new { offerId, offer.VersionId, offer.UnitPrice, currency, Quantity = 1 }, ct);
        }
        var result = await ReadOrderAsync(db, tx, subject, input.RequestId, ct);
        await tx.CommitAsync(ct);
        return result!;
    }

    internal async Task<DownloadFileResult> AccessDownloadAsync(Guid orderKey, Guid buyer, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var order = await DisputeOrderAsync(db, tx, orderKey, buyer, ct);
        var versionId = await db.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
            UPDATE dbo.DownloadOrder d SET DownloadCount=d.DownloadCount+1
            FROM dbo.ShopOrder o, dbo.DownloadOfferVersion v
            WHERE d.OrderId=@Id AND o.Id=d.OrderId AND v.VersionId=d.VersionId
              AND o.PaymentStatus=2 AND o.OrderStatus=2 AND o.ConfirmedPaidAmount=o.PayableAmount
              AND o.RefundedAmount=0 AND d.RefundKey IS NULL AND d.DownloadCount<v.DownloadLimit
              AND clock_timestamp() < o.PaidOnUtc + make_interval(days => v.DownloadDays)
              AND NOT EXISTS(SELECT 1 FROM dbo.HostedOrderDispute s WHERE s.OrderId=o.Id
                  AND (s.Decision IS NULL OR s.ApprovedRefund>0))
            RETURNING d.VersionId
            """, new { order.Id }, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("下载权尚未生效、已过期、达到次数上限或进入售后处理。", 409);
        var asset = await db.QuerySingleAsync<DownloadBody>(new CommandDefinition("""
            SELECT FileName,Body FROM dbo.DownloadOfferVersion WHERE VersionId=@versionId
            """, new { versionId }, tx, cancellationToken: ct));
        var accessId = Guid.NewGuid();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.DownloadAccess(Id,OrderId,Buyer) VALUES(@accessId,@Id,@buyer)
            """, new { accessId, order.Id, buyer }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new(accessId, asset.FileName, asset.Body);
    }

    internal async Task<DownloadOrderTerms?> ReadDownloadTermsAsync(Guid orderKey, Guid buyer, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        return await db.QuerySingleOrDefaultAsync<DownloadOrderTerms>(new CommandDefinition("""
            SELECT v.VersionId,v.FileName,v.FileDigest,v.LicenseTerms,v.PlatformName,v.DownloadDays,v.DownloadLimit,d.DownloadCount
            FROM dbo.DownloadOrder d JOIN dbo.DownloadOfferVersion v ON v.VersionId=d.VersionId
            JOIN dbo.ShopOrder o ON o.Id=d.OrderId WHERE o.ShopOrderKey=@orderKey AND o.GlobalPersonId=@buyer
            """, new { orderKey, buyer }, cancellationToken: ct));
    }

    internal async Task<DownloadRefundResult> RequestDownloadRefundAsync(Guid orderKey, Guid reviewer, Uri gateway, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        DownloadRefundResult result;
        await using (var tx = await db.BeginTransactionAsync(ct))
        {
            ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
            var order = await DisputeOrderAsync(db, tx, orderKey, null, ct);
            await RequireIndependentReviewerAsync(db, tx, order, reviewer, ct);
            result = await db.QuerySingleOrDefaultAsync<DownloadRefundResult>(new CommandDefinition("""
                SELECT RefundKey,RefundAmount AS Amount FROM dbo.DownloadOrder WHERE OrderId=@Id AND RefundKey IS NOT NULL
                """, new { order.Id }, tx, cancellationToken: ct)) ?? await db.QuerySingleOrDefaultAsync<DownloadRefundResult>(new CommandDefinition("""
                UPDATE dbo.DownloadOrder d SET RefundKey=gen_random_uuid(),RefundAmount=s.ApprovedRefund,NextRefundAttempt=clock_timestamp()
                FROM dbo.HostedOrderDispute s, dbo.ShopOrder o
                WHERE d.OrderId=@Id AND s.OrderId=d.OrderId AND o.Id=d.OrderId AND d.RefundKey IS NULL
                  AND o.OrderStatus=2 AND o.PaymentStatus=2 AND o.RefundedAmount=0 AND s.ApprovedRefund=o.ConfirmedPaidAmount
                  AND s.ApprovedRefund>0 AND EXISTS(SELECT 1 FROM dbo.OnlineStockPayment p WHERE p.ShopOrderId=o.Id AND p.Status='Applied')
                RETURNING d.RefundKey,d.RefundAmount AS Amount
                """, new { order.Id }, tx, cancellationToken: ct))
                ?? throw new ShopRegistrationException("下载退款需已确认的实收和整份授权退款决定。", 409);
            await tx.CommitAsync(ct);
        }
        await ProcessDownloadRefundsAsync(db, gateway, ct, orderKey);
        return result;
    }

    internal static async Task ProcessDownloadRefundsAsync(NpgsqlConnection db, Uri gateway, CancellationToken ct, Guid? orderKey = null)
    {
        for (var batch = 0; batch < (orderKey.HasValue ? 1 : 8); batch++)
        {
            HostedRefundDispatch? refund;
            await using (var tx = await db.BeginTransactionAsync(ct))
            {
                ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
                refund = await db.QuerySingleOrDefaultAsync<HostedRefundDispatch>(new CommandDefinition("""
                    WITH pending AS (
                        SELECT d.OrderId,p.PaymentKey FROM dbo.DownloadOrder d JOIN dbo.ShopOrder o ON o.Id=d.OrderId
                        JOIN dbo.OnlineStockPayment p ON p.ShopOrderId=o.Id AND p.Status='Applied'
                        WHERE d.RefundKey IS NOT NULL AND d.NextRefundAttempt<=clock_timestamp()
                        AND o.OrderStatus=2 AND o.PaymentStatus=2 AND o.RefundedAmount=0
                        AND (@orderKey::uuid IS NULL OR o.ShopOrderKey=@orderKey)
                        ORDER BY d.NextRefundAttempt,d.OrderId LIMIT 1 FOR UPDATE OF o SKIP LOCKED
                    )
                    UPDATE dbo.DownloadOrder d SET NextRefundAttempt=clock_timestamp()+interval '1 minute'
                    FROM pending p WHERE d.OrderId=p.OrderId RETURNING d.RefundKey,p.PaymentKey,d.RefundAmount AS Amount
                    """, new { orderKey }, tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
            }
            if (refund is null) return;
            await SendHostedRefundAsync(db, gateway, refund, ct);
        }
    }

    private static string DownloadText(string? value, int max)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > max || value.Any(char.IsControl))
            throw new ShopRegistrationException("下载商品文字字段格式无效。", 400);
        return value;
    }

    private static bool DownloadFormatMatches(string extension, byte[] body) => extension switch
    {
        ".pdf" => body.AsSpan().StartsWith("%PDF-"u8),
        ".zip" or ".docx" or ".xlsx" => DownloadArchiveMatches(extension, body),
        ".png" => body.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        _ => DownloadTextMatches(body)
    };

    private static bool DownloadArchiveMatches(string extension, byte[] body)
    {
        try
        {
            using var stream = new MemoryStream(body, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count is 0 or > 500 || archive.Entries.Any(entry => entry.FullName.StartsWith('/')
                || entry.FullName.Contains('\\') || entry.FullName.Contains(':') || entry.FullName.Split('/').Contains("..")))
                return false;
            return extension == ".zip" || archive.GetEntry("[Content_Types].xml") is not null
                && archive.GetEntry(extension == ".docx" ? "word/document.xml" : "xl/workbook.xml") is not null;
        }
        catch (InvalidDataException) { return false; }
    }

    private static bool DownloadTextMatches(byte[] body)
    {
        try { return !new UTF8Encoding(false, true).GetString(body).Contains('\0'); }
        catch (DecoderFallbackException) { return false; }
    }

    private sealed record DownloadBody(string FileName, byte[] Body);
}
