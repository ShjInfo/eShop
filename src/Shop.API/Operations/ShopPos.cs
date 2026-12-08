using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Npgsql;


namespace eShop.Shop.API;

internal static partial class ShopPos
{
    internal static bool IsPlatformMemberCode(string? code)=>code is {Length:34}&&code.StartsWith("P-",StringComparison.Ordinal)&&code.AsSpan(2).IndexOfAnyExcept("0123456789ABCDEF")<0;
    private const string ShiftColumns = "Id,ShiftKey,TerminalId,OpenedBy,OpeningCash,ClosedOnUtc,CountedCash,ExpectedCash";

    internal static async Task<PosTerminal[]> TerminalsAsync(NpgsqlConnection db, string mode, CancellationToken ct) =>
        (await db.QueryAsync<PosTerminal>(Cmd("""
            SELECT Id,TerminalKey,Name,Mode,WarehouseId,TaxRate FROM dbo.PosTerminal WHERE Mode=@mode ORDER BY Id
            """, new { mode }, null, ct))).ToArray();

    internal static async Task<PosProduct[]> ProductsAsync(NpgsqlConnection db, string mode, string query, long? terminalId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 128)
            throw Invalid("请输入商品名称、货号或条码。");
        return (await db.QueryAsync<PosProduct>(Cmd("""
            SELECT p.Id,p.Gtin Barcode,p.Sku,p.Name,p.Price,p.TrackInventory,
                CASE WHEN p.TrackInventory THEN COALESCE(b.QuantityAvailable,0) END Available,
                COALESCE(b.ReorderPoint,0) ReorderPoint,p.CatalogTypeName Category
            FROM dbo.Product p LEFT JOIN dbo.InventoryBalance b ON b.ProductId=p.Id AND b.WarehouseId=
                CASE WHEN @terminalId IS NULL THEN (SELECT Id FROM dbo.Warehouse WHERE IsDefault AND IsActive)
                     ELSE (SELECT WarehouseId FROM dbo.PosTerminal WHERE Id=@terminalId AND Mode=@mode) END
            WHERE NOT p.Deleted AND (@query='*' OR p.Gtin=@query OR p.Sku=@query OR strpos(lower(p.Name),lower(@query))>0)
                AND NOT EXISTS(SELECT 1 FROM dbo.UniquePhysicalGood g WHERE g.ProductId=p.Id)
                AND NOT EXISTS(SELECT 1 FROM dbo.LocalProductTerms t WHERE t.ProductId=p.Id)
            ORDER BY (p.Gtin=@query) DESC NULLS LAST,(p.Sku=@query) DESC NULLS LAST,p.Id LIMIT 30
            """, new { query = query.Trim(), mode, terminalId }, null, ct))).ToArray();
    }

    internal static async Task<PosActiveShift> ActiveAsync(NpgsqlConnection db, string mode, long terminal, Guid actor, bool owner, CancellationToken ct)
    {
        var latest = await db.QuerySingleOrDefaultAsync<PosShift>(Cmd("""
            SELECT s.Id,s.ShiftKey,s.TerminalId,s.OpenedBy,s.OpeningCash,s.ClosedOnUtc,s.CountedCash,s.ExpectedCash
            FROM dbo.PosShift s JOIN dbo.PosTerminal t ON t.Id=s.TerminalId
            WHERE t.Mode=@mode AND t.Id=@terminal AND (@owner OR s.OpenedBy=@actor)
            ORDER BY (s.ClosedOnUtc IS NULL) DESC,s.Id DESC LIMIT 1
            """, new { mode, terminal, actor, owner }, null, ct));
        return new(latest?.ClosedOnUtc is null ? latest : null, latest?.Id);
    }

    private static async Task<PosShiftSummary> ReadShiftSummaryAsync(NpgsqlConnection db, string mode, long shift, Guid actor,
        bool owner, CancellationToken ct, NpgsqlTransaction? tx = null) =>
        await db.QuerySingleOrDefaultAsync<PosShiftSummary>(Cmd("""
            SELECT s.Id,s.ClosedOnUtc,s.OpeningCash,s.CountedCash,COALESCE(s.ExpectedCash,s.OpeningCash+sales.cash-refunds.cash) ExpectedCash,
                sales.cash CashSales,refunds.cash CashRefunds,sales.card CardSales,refunds.card CardRefunds,sales.qr QrSales,refunds.qr QrRefunds,
                sales.manual ManualQrSales,refunds.manual ManualQrRefunds,
                CASE WHEN s.ClosedOnUtc IS NULL THEN sales.manual-refunds.manual ELSE s.ExpectedQr END ExpectedQr,
                COALESCE(checks.CountedQr,s.CountedQr) CountedQr,COALESCE(checks.Difference,s.QrDifference) QrDifference,checks.Note QrNote,
                md5(concat(s.Id,':',s.OpeningCash,':',s.ClosedOnUtc,':',sales.cash,':',sales.card,':',sales.qr,':',sales.manual,':',
                    refunds.cash,':',refunds.card,':',refunds.qr,':',refunds.manual,':',sales.payments,':',sales.lastpayment,':',
                    refunds.returns,':',refunds.lastrefund,':',COALESCE(checks.Id,0))) Revision
            FROM dbo.PosShift s JOIN dbo.PosTerminal t ON t.Id=s.TerminalId
            CROSS JOIN LATERAL (
                SELECT COALESCE(sum(p.Amount) FILTER (WHERE m.Method='Cash'),0) cash,
                       COALESCE(sum(p.Amount) FILTER (WHERE m.Method='BankCard'),0) card,
                       COALESCE(sum(p.Amount) FILTER (WHERE m.Method='AggregateQr'),0) qr,
                       COALESCE(sum(p.Amount) FILTER (WHERE m.ConfirmedBy IS NOT NULL),0) manual,
                       count(*) payments,COALESCE(max(p.Id),0) lastpayment
                FROM dbo.ShopOrder o JOIN dbo.PosPayment p ON p.ShopOrderId=o.Id
                JOIN dbo.PosPaymentTender m ON m.PaymentId=p.Id WHERE o.PosShiftId=s.Id
            ) sales
            CROSS JOIN LATERAL (
                SELECT COALESCE(sum(r.Amount) FILTER (WHERE m.Method='Cash'),0) cash,
                       COALESCE(sum(r.Amount) FILTER (WHERE m.Method='BankCard'),0) card,
                       COALESCE(sum(r.Amount) FILTER (WHERE m.Method='AggregateQr'),0) qr,
                       COALESCE(sum(r.Amount) FILTER (WHERE m.ConfirmedBy IS NOT NULL),0) manual,
                       count(*) returns,COALESCE(max(r.SalesReturnId),0) lastrefund
                FROM dbo.PosRefund r JOIN dbo.PosPaymentTender m ON m.PaymentId=r.PaymentId WHERE r.ShiftId=s.Id
            ) refunds
            LEFT JOIN LATERAL (SELECT Id,CountedQr,Difference,Note FROM dbo.PosShiftQrCheck WHERE ShiftId=s.Id ORDER BY Id DESC LIMIT 1) checks ON true
            WHERE t.Mode=@mode AND s.Id=@shift AND (@owner OR s.OpenedBy=@actor)
            """, new { mode, shift, actor, owner }, tx, ct))
        ?? throw new ShopOperationException("班次不存在。", 404, "pos_shift_not_found");

    internal static async Task<PosMember> MemberAsync(NpgsqlConnection db, string code, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<PosMember>(Cmd("SELECT MemberCode Code,dbo.member_point_available(Id) Balance FROM dbo.MemberPointAccount WHERE MemberCode=@code AND PersonId IS NOT NULL",
            new { code = Code(code) }, null, ct)) ?? throw new ShopOperationException("会员不存在。", 404, "pos_member_not_found");

    internal static Task<PosMember> RegisterMemberAsync(NpgsqlConnection db, Guid actor, string mode, string key,
        PosMemberInput input, CancellationToken ct) => Task.FromException<PosMember>(
            Invalid("本店会员必须先成为平台会员，并由客户登录平台后自愿加入；不能凭自编号码登记。"));

    internal static Task<PosCouponInfo> IssueCouponAsync(NpgsqlConnection db, Guid actor, string mode, string key,
        PosCouponInput input, CancellationToken ct) => WriteAsync(db, actor, mode, "PosCoupon", key, input, async tx =>
    {
        if (!ValidMoney(input.Discount) || input.Discount == 0 || input.ExpiresOnUtc <= DateTimeOffset.UtcNow)
            throw Invalid("优惠金额或有效期无效。");
        var coupon = await db.QuerySingleOrDefaultAsync<PosCouponInfo>(Cmd("""
            INSERT INTO dbo.PosCoupon(Code,Discount,ExpiresOnUtc) VALUES(@code,@Discount,@expires)
            ON CONFLICT DO NOTHING RETURNING Code,Discount,ExpiresOnUtc
            """, new { code = Code(input.Code), input.Discount, expires = input.ExpiresOnUtc.UtcDateTime }, tx, ct))
            ?? throw Conflict("优惠券编码已存在。", "pos_coupon_exists");
        await Audit(db, tx, actor, "PosCoupon", Guid.NewGuid(), "Issue", new { input.Discount, input.ExpiresOnUtc }, ct);
        return coupon;
    }, bindMode: false, ct);

    internal static async Task<PosCouponInfo> QuoteCouponAsync(NpgsqlConnection db, string code, CancellationToken ct)
    {
        var coupon = (await FindCouponAsync(db, null, code, ct))!;
        return new(coupon.Code, coupon.Discount, coupon.ExpiresOnUtc);
    }

    private static async Task<Coupon?> FindCouponAsync(NpgsqlConnection db, NpgsqlTransaction? tx, string? raw, CancellationToken ct)
    {
        if (raw is null)
            return null;
        var coupon = await db.QuerySingleOrDefaultAsync<Coupon>(Cmd("""
            SELECT Id,Code,Discount,ExpiresOnUtc,NULL::uuid GrantKey FROM dbo.PosCoupon WHERE Code=@code AND ExpiresOnUtc>clock_timestamp()
            """ + (tx is null ? "" : " FOR UPDATE"), new { code = Code(raw) }, tx, ct));
        if (coupon is null || await db.ExecuteScalarAsync<bool>(Cmd(
            "SELECT EXISTS (SELECT 1 FROM dbo.CouponRedemption WHERE CouponId=@Id)", coupon, tx, ct)))
            throw Conflict("优惠券无效、已过期或已使用。", "pos_coupon_unavailable");
        return coupon;
    }

    private static async Task<long?> FindMemberAsync(NpgsqlConnection db, NpgsqlTransaction tx, string? raw, CancellationToken ct)
    {
        if (raw is null)
            return null;
        return await db.ExecuteScalarAsync<long?>(Cmd("SELECT Id FROM dbo.MemberPointAccount WHERE MemberCode=@code AND PersonId IS NOT NULL",
            new { code = Code(raw) }, tx, ct)) ?? throw new ShopOperationException("会员不存在。", 404, "pos_member_not_found");
    }

    internal static async Task PostPointsAsync(NpgsqlConnection db, NpgsqlTransaction tx, long account, long order, Guid key,
        long earned, long redeemed, CancellationToken ct)
    {
        if (earned == 0 && redeemed == 0)
            return;
        var args = new { account, order, key, earned, redeemed };
        if (!await db.ExecuteScalarAsync<bool>(Cmd(
            "SELECT dbo.member_point_post(@account,@order,@key,@earned,@redeemed)", args, tx, ct)))
            throw Conflict("会员可用积分不足。若退款形成积分欠额，新积分会优先抵扣。", "pos_points_insufficient");
    }

    private static string Code(string? raw)
    {
        var code = raw?.Trim().ToUpperInvariant();
        if (code is not { Length: > 0 and <= 40 } || code.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '-'))
            throw Invalid("编码仅支持 1 至 40 位英文字母、数字和连字符。");
        return code;
    }

    private static long Points(decimal amount) => (long)decimal.Floor(amount);

    private sealed record Coupon(long Id, string Code, decimal Discount, DateTime ExpiresOnUtc, Guid? GrantKey = null)
    {
        internal HashSet<long>? EligibleProducts { get; init; }
    }

    internal static Task<PosTerminal> RegisterAsync(NpgsqlConnection db, Guid actor, string mode, string key,
        PosTerminalInput input, CancellationToken ct) => WriteAsync(db, actor, mode, "PosTerminal", key, input, async tx =>
    {
        if (input.TerminalKey == Guid.Empty || string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 120 ||
            input.WarehouseId <= 0 || input.TaxRate is < 0 or > 1 || decimal.Round(input.TaxRate, 4) != input.TaxRate)
            throw Invalid("终端名称、仓库或税率无效。");
        var terminal = await db.QuerySingleOrDefaultAsync<PosTerminal>(Cmd("""
            INSERT INTO dbo.PosTerminal(TerminalKey,Name,Mode,WarehouseId,TaxRate,CreatedBy)
            SELECT @TerminalKey,@name,@mode,Id,@TaxRate,@actor FROM dbo.Warehouse WHERE Id=@WarehouseId AND IsActive
            ON CONFLICT(TerminalKey) DO NOTHING RETURNING Id,TerminalKey,Name,Mode,WarehouseId,TaxRate
            """, new { input.TerminalKey, name = input.Name.Trim(), mode, input.WarehouseId, input.TaxRate, actor }, tx, ct))
            ?? throw Conflict("仓库不可用或终端键已使用。", "pos_terminal_unavailable");
        await Audit(db, tx, actor, "PosTerminal", terminal.TerminalKey, "Register", terminal, ct);
        return terminal;
    }, bindMode: true, ct);

    internal static async Task<PosShiftSummary> SummaryAsync(NpgsqlConnection db, string mode, long shift,
        Guid actor, bool owner, CancellationToken ct)
    {
        var summary = await ReadShiftSummaryAsync(db, mode, shift, actor, owner, ct);
        var json = await db.QuerySingleOrDefaultAsync<string>(Cmd("""
            SELECT Snapshot::text FROM dbo.PosShiftCloseSnapshot WHERE ShiftId=@shift
            """, new { shift }, null, ct));
        return json is null ? summary : summary with { CloseSnapshot = JsonSerializer.Deserialize<PosShiftCloseSnapshot>(json) };
    }

    internal static Task<PosShift> OpenAsync(NpgsqlConnection db, Guid actor, string mode, string key,
        PosOpenShift input, CancellationToken ct) => WriteAsync(db, actor, mode, "PosShiftOpen", key, input, async tx =>
    {
        await LockPosCalendarAsync(db, tx, ct);
        return await OpenShiftAsync(db, tx, actor, actor, mode, input, null, null, ct);
    }, bindMode: false, ct);

    private static async Task<PosShift> OpenShiftAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, Guid cashier, string mode,
        PosOpenShift input, long? previousShift, string? openingReason, CancellationToken ct)
    {
        if (input.ShiftKey == Guid.Empty || !ValidMoney(input.OpeningCash))
            throw Invalid("班次键或备用金金额无效。");
        var day = (await DayCutAsync(db, ct, tx)).BusinessDay.ToDateTime(TimeOnly.MinValue);
        if (await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.PosDayCloseSnapshot WHERE BusinessDay=@day)
            """, new { day }, tx, ct)))
            throw Conflict("本营业日已日结，请在下一营业日开班。", "pos_day_closed");
        var shift = await db.QuerySingleOrDefaultAsync<PosShift>(Cmd("""
            INSERT INTO dbo.PosShift(ShiftKey,TerminalId,OpenedBy,OpeningCash,BusinessDay)
            SELECT @ShiftKey,t.Id,@cashier,@OpeningCash,@day FROM dbo.PosTerminal t JOIN dbo.Warehouse w ON w.Id=t.WarehouseId
            WHERE t.Id=@TerminalId AND t.Mode=@mode AND w.IsActive
            ON CONFLICT DO NOTHING RETURNING
            """ + " " + ShiftColumns, new { input.ShiftKey, input.TerminalId, input.OpeningCash, cashier, mode, day }, tx, ct))
            ?? throw Conflict("终端不可用、已有开放班次或班次键已使用。", "pos_shift_unavailable");
        await AuditPosCloseAsync(db, tx, actor, "PosShift", shift.ShiftKey, "Open", new { shift, day, previousShift, openingReason }, ct);
        return shift;
    }

    internal static Task<PosShift> CloseAsync(NpgsqlConnection db, Guid actor, bool owner, string mode, string key,
        long shiftId, PosCloseShift input, CancellationToken ct) =>
        WriteAsync(db, actor, mode, "PosShiftClose", key, new { shiftId, input }, async tx =>
            (await CloseShiftAsync(db, tx, actor, owner, mode, shiftId, input, "close", key, input, ct)).Shift, bindMode: false, ct);

    internal static Task<PosShiftHandoverResult> HandoverAsync(NpgsqlConnection db, Guid actor, bool owner, string mode,
        string key, long shiftId, PosShiftHandover input, CancellationToken ct) =>
        WriteAsync(db, actor, mode, "PosShiftHandover", key, new { shiftId, input }, async tx =>
        {
            if (input.Close is null)
                throw Invalid("请填写交接班实点金额。");
            var opening = input.OpeningCash ?? input.Close.CountedCash ?? throw Invalid("请填写实点现金。");
            var reason = ValidateDifferenceReason(input.OpeningReason, opening != input.Close.CountedCash);
            await LockPosCalendarAsync(db, tx, ct);
            var cashier = input.NextCashier ?? actor;
            if (cashier != actor && !ShopStaffAuthorization.CanUsePos(
                    await ShopStaffAuthorization.GetRoleAsync(db, cashier, ct, exposeCashier: true, tx: tx)))
                throw Invalid("接班人必须是本店可收银的店员。");
            var (shift, snapshot) = await CloseShiftAsync(db, tx, actor, owner, mode, shiftId, input.Close, "handover", key, input, ct);
            var opened = await OpenShiftAsync(db, tx, actor, cashier, mode, new(input.NextShiftKey, shift.TerminalId, opening),
                shiftId, reason, ct);
            return new PosShiftHandoverResult(snapshot, opened) { LossWarnings = shift.LossWarnings };
        }, bindMode: false, ct);

    private static async Task<(PosShift Shift, PosShiftCloseSnapshot Snapshot)> CloseShiftAsync(NpgsqlConnection db,
        NpgsqlTransaction tx, Guid actor, bool owner, string mode, long shiftId, PosCloseShift input, string operation, string key, object document, CancellationToken ct)
    {
        if (input.CountedCash is not { } cashCount || !ValidMoney(cashCount) || input.CountedQr is not { } qrCount || !ValidMoney(qrCount)
            || input.CountedCard is not { } cardCount || !ValidMoney(cardCount))
            throw Invalid("请填写有效的实点现金、扫码和银行卡金额。");
        await LockShift(db, tx, actor, owner, shiftId, mode, ct);
        if(await db.ExecuteScalarAsync<bool>(Cmd("SELECT EXISTS(SELECT 1 FROM dbo.PosCustomerCheckout WHERE ShiftId=@shiftId AND State='CustomerReportedPaid')",new{shiftId},tx,ct)))
            throw Conflict("本班次还有客户付款待核对或待入账，请先处理后再关班。","pos_checkout_pending");
        var summary = await ReadShiftSummaryAsync(db, mode, shiftId, actor, owner, ct, tx);
        var cash = new PosDrawerAmount(summary.ExpectedCash, cashCount);
        var qr = new PosDrawerAmount(summary.QrSales - summary.QrRefunds, qrCount);
        var card = new PosDrawerAmount(summary.CardSales - summary.CardRefunds, cardCount);
        var reason = ValidateDifferenceReason(input.Note, cash.Difference != 0 || qr.Difference != 0 || card.Difference != 0);
        if(string.IsNullOrEmpty(input.ExpectedRevision)||input.ExpectedRevision!=summary.Revision)
            throw Conflict("班次汇总已变化或缺少核对版本，请刷新汇总后重新确认；已填写的实点金额请保留核对。","pos_shift_changed");
        var (rules, revision) = await ReadLossPolicyAsync(db, tx, ct);
        var difference = Math.Abs(cash.Difference) + Math.Abs(qr.Difference) + Math.Abs(card.Difference);
        var warnings = await CheckLossAsync(db, tx, actor, mode, operation, key, new { shiftId, document, cash, qr, card }, revision, ct,
            Exceeds("CloseDifference", difference, rules.CloseDifference, $"班次 #{shiftId}，差异原因：{reason}"));
        var shift = await db.QuerySingleAsync<PosShift>(Cmd("""
            UPDATE dbo.PosShift SET ClosedOnUtc=clock_timestamp(),ClosedBy=@actor,CountedCash=@counted,
                ExpectedCash=@expected,ExpectedQr=@manualExpected
            WHERE Id=@shiftId RETURNING
            """ + " " + ShiftColumns, new { shiftId, actor, counted = cash.Counted, expected = cash.Expected, manualExpected = summary.ExpectedQr }, tx, ct));
        var day = DateOnly.ParseExact(await db.QuerySingleAsync<string>(Cmd("SELECT BusinessDay::text FROM dbo.PosShift WHERE Id=@shiftId", new { shiftId }, tx, ct)), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var snapshot = new PosShiftCloseSnapshot(shift.Id, shift.TerminalId, day, shift.ClosedOnUtc!.Value, shift.OpeningCash, cash, qr, card, reason);
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosShiftCloseSnapshot(ShiftId,Snapshot) VALUES(@shiftId,CAST(@json AS jsonb))
            """, new { shiftId, json = JsonSerializer.Serialize(snapshot) }, tx, ct));
        await AuditPosCloseAsync(db, tx, actor, "PosShift", shift.ShiftKey, "Close", snapshot, ct);
        return (shift with { LossWarnings = warnings }, snapshot);
    }

    private static string? ValidateDifferenceReason(string? text, bool required)
    {
        var reason = text?.Trim();
        if (reason?.Length > 500 || (required && string.IsNullOrEmpty(reason)))
            throw Invalid("实点或交接金额有差异时须填写不超过 500 字符的原因。");
        return string.IsNullOrEmpty(reason) ? null : reason;
    }

    // Open, handover, cutover changes and daily close share a lock. Sale and refund are serialized
    // against shift close by LockShift and can only post to open shifts.
    private static Task LockPosCalendarAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct) =>
        db.ExecuteAsync(Cmd("SELECT pg_advisory_xact_lock(7270385226702756027)", null, tx, ct));

    internal static async Task<PosDayCut> DayCutAsync(NpgsqlConnection db, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        var row = await db.QuerySingleAsync<PosDayCutRow>(Cmd("""
            SELECT extract(epoch FROM PosDayCut)::numeric CutoverSeconds,
                ((clock_timestamp() AT TIME ZONE 'Asia/Shanghai') - (PosDayCut - time '00:00'))::date::text BusinessDay
            FROM dbo.ShopInstance WHERE Id=1
            """, null, tx, ct));
        return new(new TimeOnly((long)(row.CutoverSeconds * TimeSpan.TicksPerSecond)),
            DateOnly.ParseExact(row.BusinessDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed record PosDayCutRow(decimal CutoverSeconds, string BusinessDay);

    internal static Task<PosDayCut> SetDayCutAsync(NpgsqlConnection db, Guid actor, string mode, string key, PosDayCutChange input,
        CancellationToken ct) => WriteAsync(db, actor, mode, "PosDayCut", key, input, async tx =>
    {
        await LockPosCalendarAsync(db, tx, ct);
        var before = await DayCutAsync(db, ct, tx);
        await db.ExecuteAsync(Cmd("UPDATE dbo.ShopInstance SET PosDayCut=time '00:00' + (@seconds * interval '1 second') WHERE Id=1",
            new { seconds = input.Cutover.Ticks / (double)TimeSpan.TicksPerSecond }, tx, ct));
        var after = await DayCutAsync(db, ct, tx);
        await Audit(db, tx, actor, "PosDay", Guid.Empty, "SetDayCut", new { before, after }, ct);
        return after;
    }, bindMode: true, ct);

    internal static async Task<PosDaySnapshot> ReadDayAsync(NpgsqlConnection db, DateOnly day, CancellationToken ct,
        NpgsqlTransaction? tx = null) =>
        await FindDayAsync(db, day, tx, ct) ?? throw new ShopOperationException("该营业日尚未日结。", 404, "pos_day_not_closed");

    private static async Task<PosDaySnapshot?> FindDayAsync(NpgsqlConnection db, DateOnly day, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var json = await db.QuerySingleOrDefaultAsync<string>(Cmd("""
            SELECT Snapshot::text FROM dbo.PosDayCloseSnapshot WHERE BusinessDay=@day
            """, new { day = day.ToDateTime(TimeOnly.MinValue) }, tx, ct));
        return json is null ? null : JsonSerializer.Deserialize<PosDaySnapshot>(json);
    }

    internal static Task<PosDaySnapshot> CloseDayAsync(NpgsqlConnection db, Guid actor, string mode, string key, DateOnly day,
        CancellationToken ct) => WriteAsync(db, actor, mode, "PosDayClose", key, day, async tx =>
    {
        await LockPosCalendarAsync(db, tx, ct);
        if (await FindDayAsync(db, day, tx, ct) is { } previous)
            return previous;
        if (day > (await DayCutAsync(db, ct, tx)).BusinessDay)
            throw Invalid("不能日结未来的营业日。");
        var sqlDay = new { day = day.ToDateTime(TimeOnly.MinValue) };
        var counts = await db.QuerySingleAsync<PosDayShiftCounts>(Cmd("""
            SELECT count(*) Shifts,count(*) FILTER (WHERE f.ShiftId IS NULL) LegacyShifts,
                count(*) FILTER (WHERE s.ClosedOnUtc IS NULL) OpenShifts
            FROM dbo.PosShift s LEFT JOIN dbo.PosShiftCloseSnapshot f ON f.ShiftId=s.Id
            WHERE s.BusinessDay=@day
            """, sqlDay, tx, ct));
        if (counts.OpenShifts != 0)
            throw Conflict("营业日还有未关班的班次。", "pos_day_shifts_open");
        if (counts.Shifts == 0)
            throw Conflict("营业日没有班次。", "pos_day_no_shifts");
        var tenders = (await db.QueryAsync<PosDayTender>(Cmd("""
            WITH shifts AS (
                SELECT s.Id,f.Snapshot FROM dbo.PosShift s
                LEFT JOIN dbo.PosShiftCloseSnapshot f ON f.ShiftId=s.Id WHERE s.BusinessDay=@day
            ), sales AS (
                SELECT m.Method,count(*) Orders,sum(p.Amount) Sales FROM shifts s JOIN dbo.ShopOrder o ON o.PosShiftId=s.Id
                JOIN dbo.PosPayment p ON p.ShopOrderId=o.Id JOIN dbo.PosPaymentTender m ON m.PaymentId=p.Id GROUP BY m.Method
            ), refunds AS (
                SELECT m.Method,count(*) Returns,sum(r.Amount) Refunds FROM shifts s JOIN dbo.PosRefund r ON r.ShiftId=s.Id
                JOIN dbo.PosPaymentTender m ON m.PaymentId=r.PaymentId GROUP BY m.Method
            )
            SELECT methods.Method,COALESCE(sales.Orders,0) Orders,COALESCE(sales.Sales,0) Sales,
                COALESCE(refunds.Returns,0) Returns,COALESCE(refunds.Refunds,0) Refunds,
                COALESCE((SELECT sum((Snapshot->methods.Drawer->>'Difference')::numeric) FROM shifts),0) Difference
            FROM (VALUES ('Cash','Cash'),('AggregateQr','Qr'),('BankCard','Card')) methods(Method,Drawer)
            LEFT JOIN sales ON sales.Method=methods.Method LEFT JOIN refunds ON refunds.Method=methods.Method
            """, sqlDay, tx, ct))).ToArray();
        var at = await db.ExecuteScalarAsync<DateTime>(Cmd("SELECT clock_timestamp()", null, tx, ct));
        var snapshot = new PosDaySnapshot(day, counts.Shifts, counts.LegacyShifts, at, tenders);
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosDayCloseSnapshot(BusinessDay,Snapshot) VALUES(@day,CAST(@json AS jsonb))
            """, new { sqlDay.day, json = JsonSerializer.Serialize(snapshot) }, tx, ct));
        var shifts = (await db.QueryAsync<PosDayShiftAudit>(Cmd("""
            SELECT s.Id ShiftId,s.TerminalId,f.Snapshot->>'Reason' Reason
            FROM dbo.PosShift s LEFT JOIN dbo.PosShiftCloseSnapshot f ON f.ShiftId=s.Id
            WHERE s.BusinessDay=@day ORDER BY s.Id
            """, sqlDay, tx, ct))).ToArray();
        await AuditPosCloseAsync(db, tx, actor, "PosDay", Guid.Empty, "Close", new { report = snapshot, shifts }, ct);
        return snapshot;
    }, bindMode: false, ct);

    private static async Task AuditPosCloseAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor,
        string entity, Guid key, string action, object snapshot, CancellationToken ct)
    {
        var shopId = await db.ExecuteScalarAsync<int>(Cmd("SELECT GlobalShopId FROM dbo.ShopInstance WHERE Id=1", null, tx, ct));
        await Audit(db, tx, actor, entity, key, action, new { shopId, snapshot }, ct);
    }

    private sealed record PosDayShiftCounts(long Shifts, long LegacyShifts, long OpenShifts);
    private sealed record PosDayShiftAudit(long ShiftId, long TerminalId, string? Reason);

    internal static Task<PosShiftSummary> ReconcileQrAsync(NpgsqlConnection db, Guid actor, bool owner, string mode, string key,
        long shiftId, PosQrReconcile input, CancellationToken ct) =>
        WriteAsync(db, actor, mode, "PosShiftQrReconcile", key, new { shiftId, input }, async tx =>
        {
            await db.ExecuteAsync(Cmd("SELECT Id FROM dbo.PosShift WHERE Id=@shiftId FOR UPDATE", new { shiftId }, tx, ct));
            var summary = await ReadShiftSummaryAsync(db, mode, shiftId, actor, owner, ct, tx);
            if (summary.ClosedOnUtc is null)
                throw Conflict("请先关班。", "pos_shift_open");
            if (await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS(SELECT 1 FROM dbo.PosShiftCloseSnapshot WHERE ShiftId=@shiftId)
                """, new { shiftId }, tx, ct)))
                throw Conflict("关班快照已冻结。", "pos_shift_closed");
            await SaveQrCheckAsync(db, tx, actor, shiftId, summary.ExpectedQr, input.CountedQr, input.Note, ct);
            return await ReadShiftSummaryAsync(db, mode, shiftId, actor, owner, ct, tx);
        }, bindMode: false, ct);

    private static async Task SaveQrCheckAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, long shiftId,
        decimal expected, decimal? counted, string? rawNote, CancellationToken ct)
    {
        if (counted is not { } actual || !ValidMoney(actual))
            throw Invalid("请填写商户应用的实点扫码金额。");
        var difference = actual - expected;
        var note = rawNote?.Trim();
        if (note?.Length > 500 || (difference != 0 && string.IsNullOrWhiteSpace(note)))
            throw Invalid("扫码金额有差异时须填写不超过 500 字符的说明。");
        await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.PosShiftQrCheck(ShiftId,CountedQr,Difference,Note,Actor)
            VALUES(@shiftId,@actual,@difference,@note,@actor);
            """, new { expected, actual, difference, note, actor, shiftId }, tx, ct));
        var key = await db.ExecuteScalarAsync<Guid>(Cmd("SELECT ShiftKey FROM dbo.PosShift WHERE Id=@shiftId", new { shiftId }, tx, ct));
        await Audit(db, tx, actor, "PosShift", key, "QrReconcile", new { expected, actual, difference, note }, ct);
    }

    internal static Task<PosReceipt> SellAsync(NpgsqlConnection db, Guid actor, bool owner, string mode, string key,
        PosSaleInput input, bool sandboxEnabled, Func<CancellationToken, Task<bool>> checkOnline, CancellationToken ct,
        Guid? confirmedAttempt = null, Func<string, CancellationToken, Task<Guid?>>? resolvePhone = null, Action? onReplay = null) =>
        WriteAsync(db, actor, mode, confirmedAttempt is null ? "PosSale" : "PosConfirmedSale", key, input,
            tx=>SellCoreAsync(db,tx,actor,owner,mode,key,input,sandboxEnabled,checkOnline,ct,confirmedAttempt,resolvePhone),
            bindMode:false,ct,onReplay);

    private static async Task<PosReceipt> SellCoreAsync(NpgsqlConnection db,NpgsqlTransaction tx,Guid actor,bool owner,
        string mode,string key,PosSaleInput input,bool sandboxEnabled,Func<CancellationToken,Task<bool>> checkOnline,
        CancellationToken ct,Guid? confirmedAttempt,Func<string,CancellationToken,Task<Guid?>>? resolvePhone,
        CheckoutPosting? checkout=null)
        {
            if (input.SaleKey != Guid.Empty)
                await LockRequestAsync(db, tx, input.SaleKey, ct);
            if(checkout is null&&await db.ExecuteScalarAsync<bool>(Cmd("SELECT EXISTS(SELECT 1 FROM dbo.PosCustomerCheckout WHERE CheckoutKey=@SaleKey)",new{input.SaleKey},tx,ct)))
                throw Conflict("此单须从客户清单完成收银，不能另建销售。","pos_checkout_required");
            var attempt = confirmedAttempt is { } attemptKey
                ? await LockConfirmedAttemptAsync(db, tx, attemptKey, ct) : null;
            if (attempt is null && await db.ExecuteScalarAsync<bool>(Cmd("""
                SELECT EXISTS(SELECT 1 FROM dbo.PosPaymentAttempt WHERE AttemptKey=@SaleKey)
                """, new { input.SaleKey }, tx, ct)))
                throw Conflict("此单须经渠道付款确认。", "pos_channel_not_confirmed");
            if (input.SaleKey == Guid.Empty || input.Lines is not { Length: > 0 and <= 100 } || input.Lines.Any(line =>
                    line is null || line.ProductId <= 0 || line.Quantity is <= 0 or > 100000 || line.Quantity != decimal.Truncate(line.Quantity)) ||
                input.Lines.Select(line => line.ProductId).Distinct().Count() != input.Lines.Length ||
                input.Tender is not { } tender || !ValidMoney(tender.Received) ||
                (attempt is null ? tender.Provider is not ("Manual" or "Sandbox") : tender.Provider != "External") ||
                input.RedeemPoints < 0 || (input.RedeemPoints > 0 && input.MemberCode is null))
                throw Invalid("销售明细或支付参数无效。");
            var manualQr = tender is { Provider: "Manual", Method: "AggregateQr" };
            var kind = tender.Method switch { "Cash" => 0, "BankCard" => 1, "AggregateQr" => manualQr ? 1 : 3, _ => throw Invalid("支付方式无效。") };
            var reference = manualQr ? ManualQrReference(tender.Reference) : null;
            if (manualQr && (tender.QrId is not > 0 || tender.FundAccountId is not > 0))
                throw Invalid("请先选择启用的商户收款码和对应银行账户。");
            if (tender.Provider == "Sandbox" && !sandboxEnabled)
                throw Conflict("此店铺尚未启用模拟支付。", "pos_sandbox_disabled");
            if (attempt is null && mode == "local" && kind != 0 && !manualQr && !await checkOnline(ct))
                throw Conflict("当前无法验证网络连接，请使用现金支付。", "pos_non_cash_unavailable");
            var shift = await LockShift(db, tx, actor, owner && input.TerminalId is null, input.ShiftId, mode, ct);
            if (input.TerminalId.HasValue && (input.TerminalId != shift.TerminalId ||
                input.TerminalKey.HasValue && input.TerminalKey != shift.TerminalKey))
                throw Conflict("终端编号或登记标识与该班次不一致。", "pos_terminal_mismatch");
            if (manualQr)
                await ShopPosQr.RequireSelectedAsync(db, tx, tender.QrId!.Value, tender.FundAccountId!.Value, ct);
            var account = await LockFundAccount(db, tx, kind, tender.FundAccountId, ct);
            var products = (await db.QueryAsync<Product>(Cmd("""
                SELECT Id,ProductKey,Sku,Name,Price,TrackInventory FROM dbo.Product
                WHERE Id=ANY(@ids) AND NOT Deleted ORDER BY Id FOR UPDATE
                """, new { ids = input.Lines.Select(line => line.ProductId).ToArray() }, tx, ct))).ToDictionary(p => p.Id);
            if (products.Count != input.Lines.Length)
                throw new ShopOperationException("商品不存在或已删除。", 404, "product_not_found");
            await RequirePosEligibleProductsAsync(db, tx, products.Keys.ToArray(), ct);
            var platformCode=IsPlatformMemberCode(input.MemberCode);
            var member = platformCode?null:await FindMemberAsync(db, tx, input.MemberCode, ct);
            var hasLinkedMember = member is { } memberId && await db.ExecuteScalarAsync<bool>(Cmd(
                "SELECT PersonId IS NOT NULL FROM dbo.MemberPointAccount WHERE Id=@memberId", new { memberId }, tx, ct));
            var verifiedPhone = checkout?.PersonId ?? (platformCode
                ?resolvePhone is null?null:await resolvePhone(input.MemberCode!,ct)
                :hasLinkedMember ? null : await VerifyPosPhoneAsync(input.CustomerPhone, resolvePhone, ct));
            if(checkout is not null)
            {
                if(member!=checkout.MemberId||member is not null&&await db.ExecuteScalarAsync<Guid?>(Cmd("SELECT PersonId FROM dbo.MemberPointAccount WHERE Id=@member",new{member},tx,ct))!=checkout.PersonId)
                    throw Conflict("会员归属已变化，请核对本单。","pos_checkout_changed");
                if(products.Any(p=>!checkout.Prices.TryGetValue(p.Key,out var price)||price!=p.Value.Price))
                    throw Conflict("清单商品价格已变化，不能按旧金额入账，请核对已收款项。","pos_checkout_changed");
            }
            if(platformCode&&verifiedPhone is null)throw Invalid("平台会员码无效或已过期，请重新出示。");
            var originalSubtotal = input.Lines.Sum(line => products[line.ProductId].Price * line.Quantity);
            var priceOverrides = input.Lines.Where(line => line.OverridePrice.HasValue).ToArray();
            if (priceOverrides.Any(line => !ValidMoney(line.OverridePrice!.Value)))
                throw Invalid("改价金额无效。");
            if (priceOverrides.Length > 0)
            {
                if (attempt is not null)
                    throw Invalid("渠道订单不能在确认后改价。");
                var changes = priceOverrides.Select(line => new
                {
                    line.ProductId, Original = products[line.ProductId].Price, Price = line.OverridePrice!.Value
                }).ToArray();
                foreach (var change in changes)
                    products[change.ProductId] = products[change.ProductId] with { Price = change.Price };
                await Audit(db, tx, actor, "PosSale", input.SaleKey, "PriceOverride", changes, ct);
            }
            var coupon = LooksLikeGrant(input.CouponCode)
                ? await FindClaimedCouponAsync(db, tx, input.CouponCode!, member, input.Lines,
                    products.ToDictionary(entry => entry.Key, entry => entry.Value.Price), ct,verifiedPhone)
                : await FindCouponAsync(db, tx, input.CouponCode, ct);
            var subtotal = input.Lines.Sum(line => products[line.ProductId].Price * line.Quantity);
            var couponDiscount = coupon?.Discount ?? 0;
            var discount = couponDiscount + PosPointPolicy.Discount(input.RedeemPoints);
            if (attempt is not null)
            {
                var snapshot = DecodeCheckout(attempt.Checkout);
                if (couponDiscount != snapshot.CouponDiscount ||
                    products.Any(entry => !snapshot.Prices.TryGetValue(entry.Key, out var price) || price != entry.Value.Price))
                    throw Conflict("支付后商品价格或优惠已变化。", "pos_checkout_changed");
            }
            if (!ValidMoney(subtotal) || subtotal <= discount)
                throw Conflict("销售金额必须高于优惠金额。", "pos_amount_mismatch");
            string[]? warnings = null;
            if (attempt is null)
            {
                var (rules, revision) = await ReadLossPolicyAsync(db, tx, ct);
                warnings = await CheckSaleDiscountAsync(db, tx, actor, mode, "sale", key, input, input.Lines,
                    originalSubtotal, subtotal, discount, rules, revision, ct);
            }
            var couponScope = coupon?.EligibleProducts;
            var couponBase = couponScope is null ? subtotal : input.Lines.Where(line => couponScope.Contains(line.ProductId))
                .Sum(line => products[line.ProductId].Price * line.Quantity);
            var allocated = 0m;
            var grossToDate = 0m;
            var applicableToDate = 0m;
            var lines = input.Lines.OrderBy(line => line.ProductId).Select(line =>
            {
                var product = products[line.ProductId];
                var gross = product.Price * line.Quantity;
                grossToDate += gross;
                if (couponScope is null || couponScope.Contains(line.ProductId))
                    applicableToDate += gross;
                var discountToDate = couponScope is null
                    ? decimal.Round(discount * (grossToDate / subtotal), 4, MidpointRounding.AwayFromZero)
                    : decimal.Round(couponDiscount * applicableToDate / couponBase, 4, MidpointRounding.AwayFromZero)
                      + decimal.Round((discount - couponDiscount) * (grossToDate - couponDiscount * applicableToDate / couponBase) /
                          (subtotal - couponDiscount), 4, MidpointRounding.AwayFromZero);
                var lineDiscount = discountToDate - allocated;
                allocated = discountToDate;
                var amount = gross - lineDiscount;
                return new SaleLine(product, line.Quantity, amount,
                    decimal.Round(amount * shift.TaxRate / (1 + shift.TaxRate), 4, MidpointRounding.AwayFromZero), lineDiscount);
            }).ToArray();
            var amount = lines.Sum(line => line.Amount);
            var tax = lines.Sum(line => line.Tax);
            if (input.ExpectedAmount is { } expected && expected != amount ||
                tender.Received < amount || (kind != 0 && tender.Received != amount))
                throw Conflict("实收与应收不匹配，请重新核对商品和金额。", "pos_amount_mismatch");

            var receipt = await ShopSales.NextNumberAsync(db, tx, "POS", ct);
            var orderId = await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
                INSERT INTO dbo.ShopOrder(ShopOrderKey,OrderNumber,CurrencyCode,Subtotal,DiscountAmount,TaxAmount,PayableAmount,
                    Channel,PosTerminalId,PosShiftId,ReceiptNumber,PaymentStatus,PosMemberId,PosRedeemedPoints)
                VALUES(@SaleKey,@receipt,'CNY',@subtotal,@discount,@tax,@amount,'InStore',@TerminalId,@ShiftId,@receipt,2,@memberId,@RedeemPoints)
                ON CONFLICT (ShopOrderKey) DO NOTHING RETURNING Id
                """, new { input.SaleKey, receipt, subtotal, discount, amount, tax, shift.TerminalId, input.ShiftId, memberId = member, input.RedeemPoints }, tx, ct))
                ?? throw Conflict("销售键已使用，请用原幂等键查询结果。", "duplicate_request");
            await BindPosCustomerAsync(db, tx, input, orderId, member, actor, verifiedPhone, ct,checkout is null?null:"ConfirmedCheckout");
            var items = new List<ShopSalesDeliveryRequestLine>();
            foreach (var line in lines)
            {
                var p = line.Product;
                var item = await db.QuerySingleAsync<long>(Cmd("""
                    INSERT INTO dbo.ShopOrderItem(ShopOrderId,ProductId,ProductKey,Sku,ProductName,UnitPrice,Quantity,
                        TaxAmount,LineTotal,TrackInventorySnapshot,DiscountAmount)
                    VALUES(@orderId,@Id,@ProductKey,@Sku,@Name,@Price,@Quantity,@Tax,@Amount,@TrackInventory,@Discount) RETURNING Id
                    """, new { orderId, p.Id, p.ProductKey, p.Sku, p.Name, p.Price, line.Quantity, line.Tax, line.Amount, line.Discount,
                        p.TrackInventory }, tx, ct));
                items.Add(new(item, line.Quantity));
            }

            var funding = new ShopPostingRules.PosFunding(account, kind);
            await ShopSales.DeliverPosAsync(db, tx, orderId, input.SaleKey, shift.WarehouseId, items.ToArray(), actor, funding, ct);
            var paymentKey = Guid.NewGuid();
            var fund = await ShopFunds.PostPosAsync(db, tx, actor, paymentKey, account, amount, refund: false, ct,simulated:tender.Provider=="Sandbox");
            await db.ExecuteAsync(Cmd("""
                WITH payment AS (
                    INSERT INTO dbo.PosPayment(PaymentKey,ShopOrderId,Provider,Amount)
                    VALUES(@paymentKey,@orderId,@Provider,@amount) RETURNING Id
                )
                INSERT INTO dbo.PosPaymentTender(PaymentId,Method,Received,ChangeDue,FundTransactionId,Reference,ConfirmedBy,ConfirmedOnUtc)
                SELECT Id,@Method,@Received,@change,@fundId,@reference,
                    CASE WHEN @manualQr THEN @actor END,CASE WHEN @manualQr THEN clock_timestamp() END FROM payment;
                UPDATE dbo.ShopOrder SET OrderStatus=6,CompletedOnUtc=CURRENT_TIMESTAMP WHERE Id=@orderId;
                """, new { paymentKey, orderId, tender.Provider, tender.Method, tender.Received, amount,
                    change = tender.Received - amount, fundId = fund.Id, reference, manualQr, actor }, tx, ct));
            if (coupon?.GrantKey is { } grant)
                await ConsumeClaimedCouponAsync(db, tx, grant, orderId, actor, couponDiscount, ct);
            else if (coupon is not null)
                await db.ExecuteAsync(Cmd("INSERT INTO dbo.CouponRedemption(CouponId,ShopOrderId,Discount) VALUES(@id,@orderId,@discount)",
                    new { coupon.Id, orderId, discount = couponDiscount }, tx, ct));
            if (member is { } accountId)
                await PostPointsAsync(db, tx, accountId, orderId, input.SaleKey, Points(amount), input.RedeemPoints, ct);
            if (attempt is not null)
                await db.ExecuteAsync(Cmd("UPDATE dbo.PosPaymentAttempt SET State='Posted',ShopOrderId=@orderId WHERE AttemptKey=@AttemptKey",
                    new { orderId, attempt.AttemptKey }, tx, ct));
            await db.ExecuteAsync(Cmd("""
                SELECT dbo.shop_task_payment(@orderId,clock_timestamp())
                """, new { orderId }, tx, ct));
            await Audit(db, tx, actor, "PosSale", input.SaleKey, "Post", new { orderId, input.ShiftId, shift.TerminalId, amount, tax, discount, memberId = member }, ct);
            await IssueElectronicReceiptAsync(db,tx,orderId,ct);
            return (await ReceiptAsync(db, orderId, mode, tx, ct)) with { LossWarnings = warnings };
        }

    internal static Task<PosRefundResult> RefundAsync(NpgsqlConnection db, Guid actor, bool owner, string mode, string key,
        long orderId, PosRefundInput input, Func<CancellationToken, Task<bool>> checkOnline, CancellationToken ct,
        Guid? confirmedRefund = null) =>
        WriteAsync(db, actor, mode, confirmedRefund is null ? "PosRefund" : "PosConfirmedRefund", key, new { orderId, input }, async tx =>
        {
            var refund = confirmedRefund is { } refundKey ? await LockConfirmedRefundAsync(db, tx, refundKey, orderId, ct) : null;
            if (input.Lines is not { Length: > 0 and <= 100 } || input.Lines.Any(line => line is null) || input.Reason?.Length > 500)
                throw Invalid("退货明细或原因无效。");
            var shift = await LockShift(db, tx, actor, owner, input.ShiftId, mode, ct);
            var paid = await db.QuerySingleOrDefaultAsync<Paid>(Cmd("""
                SELECT p.Id,p.Amount,p.RefundedAmount,t.Method,f.FundAccountId,o.PosMemberId,o.PosRedeemedPoints,p.Provider,t.Reference
                FROM dbo.ShopOrder o JOIN dbo.PosPayment p ON p.ShopOrderId=o.Id
                JOIN dbo.PosPaymentTender t ON t.PaymentId=p.Id JOIN dbo.FundTransaction f ON f.Id=t.FundTransactionId
                WHERE o.Id=@orderId AND o.Channel='InStore' AND o.PosTerminalId=@TerminalId FOR UPDATE OF o,p
                """, new { orderId, shift.TerminalId }, tx, ct))
                ?? throw new ShopOperationException("本终端的原销售单不存在。", 404, "pos_sale_not_found");
            var kind = paid.Method switch { "Cash" => 0, "BankCard" => 1, _ => 3 };
            var manualQr = paid is { Provider: "Manual", Method: "AggregateQr", Reference: not null };
            var reference = manualQr ? ManualQrReference(input.Reference) : null;
            if (manualQr)
                kind = 1;
            if ((paid.Provider == "External") != (refund is not null))
                throw Conflict("渠道支付须经渠道确认后退款。", "pos_refund_requires_channel");
            if (refund is null && mode == "local" && kind != 0 && !manualQr && !await checkOnline(ct))
                throw Conflict("当前无法验证网络连接，无法退回非现金付款。", "pos_non_cash_unavailable");
            if (refund is null)
                await LockLossRefundsAsync(db, tx, ct);
            var account = await LockFundAccount(db, tx, kind, paid.FundAccountId, ct, refund: true);
            var result = await ShopSales.ReturnPosAsync(db, tx, orderId,
                "POS:" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key))),
                input, actor, new(account, kind), ct);
            var amount = await db.ExecuteScalarAsync<decimal>(Cmd("""
                SELECT COALESCE(-sum(Revenue),0) FROM dbo.shop_gross_profit_events(@orderId) WHERE EventKey=@ReturnKey
                """, new { orderId, result.ReturnKey }, tx, ct));
            if (refund is not null && amount != refund.Amount)
                throw Conflict("渠道退款金额与原单应退金额不符。", "pos_channel_amount_mismatch");
            if (amount <= 0 || amount > paid.Amount - paid.RefundedAmount)
                throw Conflict("退款金额超过原付款余额或为零。", "pos_refund_exceeds_payment");
            var warnings = refund is null ? await CheckRefundLossAsync(db, tx, actor, mode, "refund", key, new { orderId, input },
                amount, $"销售单 #{orderId}，退货行 {string.Join(",", input.Lines.Select(line => line.DeliveryItemId))}", ct) : null;
            var fund = await ShopFunds.PostPosAsync(db, tx, actor, result.ReturnKey, account, amount, refund: true, ct,simulated:paid.Provider=="Sandbox");
            if (paid.PosMemberId is { } memberId)
            {
                var before = paid.Amount - paid.RefundedAmount;
                var after = before - amount;
                var restored = Points(paid.PosRedeemedPoints * ((paid.RefundedAmount + amount) / paid.Amount))
                    - Points(paid.PosRedeemedPoints * (paid.RefundedAmount / paid.Amount));
                await PostPointsAsync(db, tx, memberId, orderId, result.ReturnKey, Points(after) - Points(before), -restored, ct);
            }
            var status = await db.QuerySingleAsync<string>(Cmd("""
                INSERT INTO dbo.PosRefund(SalesReturnId,PaymentId,ShiftId,Amount,FundTransactionId,Reference)
                VALUES(@returnId,@Id,@ShiftId,@amount,@fundId,@reference);
                UPDATE dbo.PosPayment SET RefundedAmount=RefundedAmount+@amount WHERE Id=@Id RETURNING Status;
                """, new { returnId = result.Id, paid.Id, input.ShiftId, amount, fundId = fund.Id, reference }, tx, ct));
            if (paid.RefundedAmount + amount == paid.Amount)
                await RestoreClaimedCouponAsync(db, tx, orderId, actor, ct);
            await Audit(db, tx, actor, "PosSale", result.ReturnKey, "Refund", new { orderId, input.ShiftId, amount, reference }, ct);
            if (refund is not null)
                await db.ExecuteAsync(Cmd("UPDATE dbo.PosRefundRequest SET State='Posted',SalesReturnId=@id WHERE RefundKey=@RefundKey",
                    new { result.Id, refund.RefundKey }, tx, ct));
            return new PosRefundResult(result, amount, paid.RefundedAmount + amount, status) { LossWarnings = warnings };
        }, bindMode: false, ct);

    internal static async Task<PosReceipt> ReceiptAsync(NpgsqlConnection db, long orderId, string mode, NpgsqlTransaction? tx,
        CancellationToken ct)
    {
        using var rows = await db.QueryMultipleAsync(Cmd("""
            SELECT o.Id OrderId,o.ShopOrderKey SaleKey,o.ReceiptNumber,s.Name ShopName,t.Name Terminal,f.CreatedBy Cashier,
                o.CreatedOnUtc,p.Amount,o.TaxAmount Tax,p.PaymentKey,p.Provider,m.Method,m.Received,m.ChangeDue,p.RefundedAmount,p.Status PaymentStatus,
                o.DiscountAmount Discount,a.MemberCode,COALESCE(pt.Earned,0) PointsEarned,COALESCE(a.Balance,0) PointsBalance,COALESCE(c.Code,'G-'||upper(replace(gu.GrantKey::text,'-',''))) CouponCode,
                o.PosRedeemedPoints PointsRedeemed,m.Reference,
                (m.Reference IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.PosPaymentTender other
                    WHERE other.Reference=m.Reference AND other.PaymentId<>m.PaymentId)) ReferenceRepeated,
                s.GlobalShopId ShopId,o.PosShiftId ShiftId,
                CASE WHEN o.GlobalPersonId IS NULL AND o.PosClaimExpiresUtc>now() THEN o.PosClaimToken END ClaimToken,
                CASE WHEN er.RevokedOnUtc IS NULL AND er.ExpiresOnUtc>clock_timestamp() THEN er.Token END ElectronicToken,
                s.PosReceiptAddress ShopAddress
            FROM dbo.ShopOrder o JOIN dbo.PosPayment p ON p.ShopOrderId=o.Id JOIN dbo.PosPaymentTender m ON m.PaymentId=p.Id
            JOIN dbo.PosTerminal t ON t.Id=o.PosTerminalId JOIN dbo.FundTransaction f ON f.Id=m.FundTransactionId
            LEFT JOIN dbo.PosElectronicReceipt er ON er.OrderId=o.Id
            LEFT JOIN dbo.MemberPointAccount a ON a.Id=o.PosMemberId
            LEFT JOIN dbo.MemberPointTransaction pt ON pt.EventKey=o.ShopOrderKey AND pt.ShopOrderId=o.Id
            LEFT JOIN dbo.ShopCouponGrantUse gu ON gu.OrderId=o.Id
            LEFT JOIN dbo.CouponRedemption cr ON cr.ShopOrderId=o.Id LEFT JOIN dbo.PosCoupon c ON c.Id=cr.CouponId
            CROSS JOIN dbo.ShopInstance s WHERE o.Id=@orderId AND o.Channel='InStore' AND t.Mode=@mode;
            SELECT d.Id DeliveryItemId,i.ProductName,d.Quantity,d.UnitPrice,i.LineTotal Amount,i.DiscountAmount Discount FROM dbo.ShopOrderItem i
            JOIN dbo.SalesDeliveryItem d ON d.ShopOrderItemId=i.Id WHERE i.ShopOrderId=@orderId ORDER BY i.Id;
            """, new { orderId, mode }, tx, ct));
        var header = await rows.ReadSingleOrDefaultAsync<ReceiptHeader>()
            ?? throw new ShopOperationException("POS 销售单不存在。", 404, "pos_sale_not_found");
        return new(header.OrderId, header.SaleKey, header.ReceiptNumber, header.ShopName, header.Terminal, header.Cashier,
            header.CreatedOnUtc, header.Amount, header.Tax, header.PaymentKey, header.Provider, header.Method, header.Received,
            header.ChangeDue, header.RefundedAmount, header.PaymentStatus, (await rows.ReadAsync<PosReceiptLine>()).ToArray(),
            header.Discount, header.MemberCode, header.PointsEarned, header.PointsBalance, header.CouponCode, header.PointsRedeemed,
            header.Reference, header.ReferenceRepeated)
        {
            ShopId = header.ShopId, ShiftId = header.ShiftId, ElectronicToken=header.ElectronicToken, ShopAddress=header.ShopAddress,
            ClaimCode = header.ClaimToken is { } token ? $"ESHOP-POS:{header.ShopId}:{token:N}" : null
        };
    }

    private static async Task RequirePosEligibleProductsAsync(NpgsqlConnection db, NpgsqlTransaction tx, long[] ids, CancellationToken ct)
    {
        if (await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM dbo.UniquePhysicalGood WHERE ProductId=ANY(@ids))
                OR EXISTS(SELECT 1 FROM dbo.LocalProductTerms WHERE ProductId=ANY(@ids))
            """, new { ids }, tx, ct)))
            throw Conflict("此商品须在商城按成交约定下单和履约。", "product_requires_hosted_order");
    }

    private static async Task<T> WriteAsync<T>(NpgsqlConnection db, Guid actor, string mode, string operation,
        string key, object input, Func<NpgsqlTransaction, Task<T>> write, bool bindMode, CancellationToken ct, Action? onReplay = null)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        if (bindMode)
            await db.ExecuteAsync(Cmd("SELECT Id FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE", null, tx, ct));
        ShopOperationGate.EnsureInventoryEnabled(await ShopOperationGate.EnsureWritableAsync(db, tx, ct));
        if (bindMode)
            await db.ExecuteAsync(Cmd("UPDATE dbo.ShopInstance SET HostingMode=@mode WHERE Id=1 AND HostingMode IS NULL", new { mode }, tx, ct));
        var authority = await db.ExecuteScalarAsync<string>(Cmd("SELECT HostingMode FROM dbo.ShopInstance WHERE Id=1", null, tx, ct));
        if (authority != mode)
            throw Conflict("当前接口与店铺 POS 承载方式不一致。", "pos_hosting_mode_mismatch");
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { actor, mode, input })));
        var args = new { operation, key, fingerprint };
        var inserted = await db.ExecuteAsync(Cmd("""
            INSERT INTO dbo.ShopOperationRequest(Operation,RequestKey,RequestHash) VALUES(@operation,@key,@fingerprint)
            ON CONFLICT(Operation,RequestKey) DO NOTHING
            """, args, tx, ct));
        if (inserted == 0)
        {
            var replay = await db.QuerySingleAsync<Request>(Cmd("""
                SELECT RequestHash,ResultJson::text ResultJson FROM dbo.ShopOperationRequest WHERE Operation=@operation AND RequestKey=@key
                """, args, tx, ct));
            if (replay.RequestHash != fingerprint)
                throw Conflict("幂等键已用于不同的请求。", "duplicate_request");
            await tx.CommitAsync(ct);
            onReplay?.Invoke();
            return JsonSerializer.Deserialize<T>(replay.ResultJson)!;
        }

        T result;
        try
        {
            result = await write(tx);
        }
        catch (LossDenied error)
        {
            await tx.RollbackAsync(ct);
            await PersistLossDenialAsync(db, error, ct);
            throw;
        }
        await db.ExecuteAsync(Cmd("""
            UPDATE dbo.ShopOperationRequest SET ResultJson=CAST(@json AS jsonb) WHERE Operation=@operation AND RequestKey=@key
            """, new { operation, key, json = JsonSerializer.Serialize(result) }, tx, ct));
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task<ActiveShift> LockShift(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, bool owner,
        long shiftId, string mode, CancellationToken ct)
    {
        var shift = await db.QuerySingleOrDefaultAsync<ActiveShift>(Cmd("""
            SELECT s.TerminalId,s.OpenedBy,t.WarehouseId,t.TaxRate,t.TerminalKey FROM dbo.PosShift s
            JOIN dbo.PosTerminal t ON t.Id=s.TerminalId
            WHERE s.Id=@shiftId AND s.ClosedOnUtc IS NULL AND t.Mode=@mode FOR UPDATE OF s
            """, new { shiftId, mode }, tx, ct)) ?? throw Conflict("班次不存在或已关班。", "pos_shift_closed");
        if (!owner && shift.OpenedBy != actor)
            throw new ShopOperationException("仅能操作自己的班次。", 403, "forbidden");
        return shift;
    }

    private static async Task<long> LockFundAccount(NpgsqlConnection db, NpgsqlTransaction tx, int kind,
        long? accountId, CancellationToken ct, bool refund = false) =>
        await db.QuerySingleOrDefaultAsync<long?>(Cmd("""
            SELECT Id FROM dbo.FundAccount
            WHERE IsActive AND (@accountId IS NULL OR Id=@accountId)
                AND (Kind=@kind OR (@kind=3 AND Kind=2 AND (@accountId IS NULL OR @refund)))
            ORDER BY (Kind=@kind) DESC,IsDefault DESC,Id LIMIT 1 FOR UPDATE
            """, new { kind, accountId, refund }, tx, ct)) ?? throw Conflict("对应的资金账户不可用。", "pos_fund_account_unavailable");

    private static Task Audit(NpgsqlConnection db, NpgsqlTransaction tx, Guid actor, string entity, Guid id,
        string action, object data, CancellationToken ct) =>
        ShopAuditWriter.WriteAsync(db, tx, entity, id, action, actor, null, data, ct);

    private static CommandDefinition Cmd(string sql, object? args, NpgsqlTransaction? tx, CancellationToken ct) =>
        new(sql, args, tx, cancellationToken: ct);

    private static bool ValidMoney(decimal value) => value is >= 0 and < 100_000_000_000_000m && decimal.Round(value, 4) == value;
    private static ShopOperationException Invalid(string message) => new(message, 400, "validation_error");
    private static ShopOperationException Conflict(string message, string code) => new(message, 409, code);
    private sealed record Request(string RequestHash, string ResultJson);
    private sealed record ActiveShift(long TerminalId, Guid OpenedBy, long WarehouseId, decimal TaxRate, Guid TerminalKey);
    private sealed record Product(long Id, Guid ProductKey, string? Sku, string Name, decimal Price, bool TrackInventory);
    private sealed record SaleLine(Product Product, decimal Quantity, decimal Amount, decimal Tax, decimal Discount);
    private sealed record Paid(long Id, decimal Amount, decimal RefundedAmount, string Method, long FundAccountId, long? PosMemberId,
        long PosRedeemedPoints, string Provider, string? Reference);
    private sealed record ReceiptHeader(long OrderId, Guid SaleKey, string ReceiptNumber, string ShopName, string Terminal,
        Guid Cashier, DateTime CreatedOnUtc, decimal Amount, decimal Tax, Guid PaymentKey, string Provider, string Method, decimal Received,
        decimal ChangeDue, decimal RefundedAmount, string PaymentStatus, decimal Discount, string? MemberCode,
        long PointsEarned, long PointsBalance, string? CouponCode, long PointsRedeemed, string? Reference, bool ReferenceRepeated,
        int ShopId, long ShiftId, Guid? ClaimToken,string? ElectronicToken,string? ShopAddress);

    private static string ManualQrReference(string? raw) =>
        raw?.Trim() is { Length: > 0 and <= 80 } value && !value.Any(char.IsControl)
            ? value : throw Invalid("请填写 1 至 80 字符的商户到账或退款参考号。");
}
