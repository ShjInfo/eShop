using System.Data;
using System.Globalization;
using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

// A confirmed bill is corrected by a red reversal followed by a new billing round.
// The original voucher and the reversal stay immutable; only the billing month pointer
// is reopened so the shop can be billed again with corrected figures.
internal static partial class PlatformFeeAccounting
{
    internal static void MapPlatformFeeCorrections(RouteGroupBuilder routes)
    {
        routes.MapGet("/accounting/reversals", ReversalsAsync);
        routes.MapPost("/accounting/bills/{month}/{shopId:int}/reverse", ReverseAsync);
        routes.MapGet("/accounting/legacy-receipts", LegacyReceiptsAsync);
        routes.MapPost("/accounting/legacy-receipts/{voucherId:long}/allocate", AllocateLegacyAsync);
    }

    private static async Task<IResult> ReversalsAsync(string? month, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        var rows = await db.QueryAsync<PlatformFeeReversal>(new CommandDefinition(ReversalsSql,
            new { period, shopId = (int?)null }, cancellationToken: ct));
        return Results.Ok(rows.ToArray());
    }

    private const string ReversalsSql = """
            SELECT r.id,r.voucher_id VoucherId,r.shop_id ShopId,s.name ShopName,v.reference Reference,
                v.posting_date PostingDate,r.transaction_fee TransactionFee,r.tool_fee ToolFee,
                r.reason Reason,r.actor Actor,r.recorded_at RecordedAt
            FROM platform_finance.bill_reversal r
            JOIN platform_finance.fee_voucher v ON v.id=r.voucher_id
            JOIN dbo.shop s ON s.id=r.shop_id
            WHERE r.month_start=@period AND (@shopId IS NULL OR r.shop_id=@shopId) ORDER BY r.id DESC
            """;

    private static async Task<IResult> ReverseAsync(string month, int shopId, PlatformFeeReversalRequest input,
        HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        if (shopId <= 0) return Results.BadRequest(new { detail = "请选择需要红冲的店铺账单。" });
        var reason = input.Reason?.Trim() ?? "";
        if (reason.Length is < 2 or > 200) return Results.BadRequest(new { detail = "请填写红冲原因，2 至 200 字。" });
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        CommandDefinition Cmd(string sql, object args) => new(sql, args, tx, cancellationToken: ct);
        // Lock the latest bill so two operators cannot reverse the same billing round in parallel.
        await db.ExecuteScalarAsync<int?>(Cmd("SELECT id FROM dbo.shop WHERE id=@shopId FOR UPDATE", new { shopId }));
        var bill = await db.QuerySingleOrDefaultAsync<BillRow>(Cmd("""
            SELECT id Id,transaction_fee TransactionFee,tool_fee ToolFee,legacy Legacy,reference Reference
            FROM platform_finance.fee_voucher
            WHERE month_start=@period AND shop_id=@shopId AND kind='bill' AND campaign_id IS NULL
            ORDER BY billing_round DESC,id DESC LIMIT 1 FOR UPDATE
            """, new { period, shopId }));
        if (bill is null) return Results.Conflict(new { detail = "该店该月没有已出账的账单，无需红冲。" });
        if (bill.Legacy) return Results.Conflict(new { detail = "历史确认账单不能红冲，请按原期间核对处理。" });
        var existing = await db.QuerySingleOrDefaultAsync<string?>(Cmd("""
            SELECT reason FROM platform_finance.bill_reversal WHERE voucher_id=@voucher FOR UPDATE
            """, new { voucher = bill.Id }));
        if (existing is not null)
            return existing == reason ? Results.NoContent() : Results.Conflict(new { detail = "该账单已红冲，请核对原红冲原因。" });
        var received = await db.ExecuteScalarAsync<decimal>(Cmd("""
            SELECT COALESCE(sum(cash_amount),0) FROM platform_finance.fee_voucher
            WHERE month_start=@period AND shop_id=@shopId AND kind='receipt' AND campaign_id IS NULL
            """, new { period, shopId }));
        if (received > 0)
            return Results.Conflict(new { detail = "该账单已有到账核销，不能直接红冲；请先核对到账处理。" });
        await db.ExecuteAsync(Cmd("""
            INSERT INTO platform_finance.bill_reversal(voucher_id,month_start,shop_id,transaction_fee,tool_fee,reason,actor)
            VALUES(@voucher,@period,@shopId,@fee,@tool,@reason,@actor)
            """, new { voucher = bill.Id, period, shopId, fee = bill.TransactionFee, tool = bill.ToolFee, reason, actor }));
        await db.ExecuteAsync(Cmd("""
            UPDATE billing.platform_shop_fee_month
            SET billed_at=NULL,bill_reference=NULL,billed_by=NULL,net_sales=NULL,transaction_fee=NULL,billed_tool_fee=NULL
            WHERE month_start=@period AND shop_id=@shopId AND billed_at IS NOT NULL
            """, new { period, shopId }));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> LegacyReceiptsAsync(string? month, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.FinanceActorAsync(http, repository, ct) is null) return Results.Forbid();
        if (!PlatformFeeReports.TryMonth(month, out var period)) return PlatformFeeReports.InvalidMonth();
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        var rows = await db.QueryAsync<PlatformLegacyReceipt>(new CommandDefinition("""
            SELECT v.id Id,v.shop_id ShopId,s.name ShopName,v.reference Reference,v.posting_date PostingDate,
                v.cash_amount Amount,a.bank_account_id BankAccountId,b.label BankLabel,a.value_date ValueDate,
                a.reason Reason,a.actor Actor,a.recorded_at RecordedAt
            FROM platform_finance.fee_voucher v
            JOIN dbo.shop s ON s.id=v.shop_id
            LEFT JOIN platform_finance.legacy_receipt_allocation a ON a.voucher_id=v.id
            LEFT JOIN platform_finance.bank_account b ON b.id=a.bank_account_id
            WHERE v.month_start=@period AND v.kind='receipt' AND v.legacy
            ORDER BY v.posting_date,v.id
            """, new { period }, cancellationToken: ct));
        return Results.Ok(rows.ToArray());
    }

    private static async Task<IResult> AllocateLegacyAsync(long voucherId, PlatformLegacyReceiptAllocation input,
        HttpContext http, PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        // Allocating an old receipt to a bank account is a platform-owner action.
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        var reason = input.Reason?.Trim() ?? "";
        if (input.BankAccountId <= 0 || input.ValueDate.Year < 2000 || input.ValueDate > PlatformFeeReports.Today()
            || reason.Length is < 2 or > 200)
            return Results.BadRequest(new { detail = "请选择总部银行账户、填写银行入账日期和 2 至 200 字的归集依据。" });
        await using var db = new NpgsqlConnection(config.GetConnectionString("platformdb"));
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        CommandDefinition Cmd(string sql, object args) => new(sql, args, tx, cancellationToken: ct);
        var receipt = await db.QuerySingleOrDefaultAsync<LegacyRow>(Cmd("""
            SELECT id Id,kind Kind,legacy Legacy,campaign_id CampaignId,cash_amount Amount
            FROM platform_finance.fee_voucher WHERE id=@voucher FOR UPDATE
            """, new { voucher = voucherId }));
        if (receipt is null) return Results.NotFound();
        if (receipt.Kind != "receipt" || !receipt.Legacy || receipt.CampaignId.HasValue || receipt.Amount <= 0)
            return Results.Conflict(new { detail = "该凭据不是可归集的历史到账，请刷新后核对。" });
        var existing = await db.QuerySingleOrDefaultAsync<AllocationRow>(Cmd("""
            SELECT bank_account_id BankAccountId,value_date ValueDate,reason Reason
            FROM platform_finance.legacy_receipt_allocation WHERE voucher_id=@voucher
            """, new { voucher = voucherId }));
        if (existing is not null)
            return existing.BankAccountId == input.BankAccountId && existing.ValueDate == input.ValueDate && existing.Reason == reason
                ? Results.NoContent() : Results.Conflict(new { detail = "该历史到账已归集，请核对原账户和日期。" });
        if (!await db.ExecuteScalarAsync<bool>(Cmd("""
            SELECT EXISTS(SELECT 1 FROM platform_finance.bank_account
                WHERE id=@bank AND account_set_id=1 AND district_id IS NULL AND active FOR SHARE)
            """, new { bank = input.BankAccountId })))
            return Results.Conflict(new { detail = "银行账户已停用或不属于总部，请重新选择。" });
        await db.ExecuteAsync(Cmd("""
            INSERT INTO platform_finance.legacy_receipt_allocation(voucher_id,bank_account_id,value_date,reason,actor)
            VALUES(@voucher,@bank,@date,@reason,@actor)
            """, new { voucher = voucherId, bank = input.BankAccountId, date = input.ValueDate, reason, actor }));
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private sealed record BillRow(long Id, decimal TransactionFee, decimal ToolFee, bool Legacy, string Reference);
    private sealed record LegacyRow(long Id, string Kind, bool Legacy, long? CampaignId, decimal Amount);
    private sealed record AllocationRow(long BankAccountId, DateOnly ValueDate, string Reason);
}
