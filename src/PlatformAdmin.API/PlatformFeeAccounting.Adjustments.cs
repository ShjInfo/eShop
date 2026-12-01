using Dapper;
using eShop.PlatformBilling;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static partial class PlatformFeeAccounting
{
    private static bool IsAdjustmentAsset(string code) => code is "1801" or "1601" or "1602";

    private static async Task<IResult> SavePeriodAdjustmentAsync(PlatformPeriodAdjustmentInput input, HttpContext http,
        PlatformAdminRepository repository, IConfiguration config, CancellationToken ct)
    {
        if (await PlatformFeeReports.ActorAsync(http, repository, ct) is not { } actor) return Results.Forbid();
        Guid? district = null;
        if (input.Center != "hq")
        {
            if (!Guid.TryParseExact(input.Center, "D", out var id) || id == Guid.Empty) return FundsError("请选择有效责任中心。");
            district = id;
        }
        var (caption, credit) = input.Kind switch
        {
            "accrual" => ("费用计提", "2241"),
            "amortization" => ("长期待摊费用摊销", "1801"),
            "depreciation" => ("固定资产折旧", "1602"),
            _ => ("", "")
        };
        var auxiliary = input.Auxiliary?.Trim() ?? "";
        var reference = input.Reference?.Trim() ?? "";
        var note = input.Note?.Trim() ?? "";
        if (credit.Length == 0 || auxiliary.Length is < 1 or > 180 || reference.Length is < 1 or > 180 ||
            note.Length is < 1 or > 180 || !ValidJournalAmount(input.Amount) || input.Amount <= 0)
            return FundsError("请核对业务类型、辅助项目、计提依据和金额。");
        var adjustment = input with { Center = district?.ToString("D") ?? "hq", Auxiliary = auxiliary };
        return await SaveJournalCoreAsync(new(input.Id, 0, input.PostingDate, $"{caption} · {note}", reference,
            [new("6602", auxiliary, null, input.Amount, 0), new(credit, auxiliary, null, 0, input.Amount)], true),
            actor, district, config, ct, adjustment: adjustment);
    }

    private static Task LockPeriodAdjustmentsAsync(NpgsqlConnection db, NpgsqlTransaction tx, string center, CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            SELECT pg_advisory_xact_lock(hashtextextended('platform-period-adjustment:'||@center,0))
            """, new { center }, tx, cancellationToken: ct));

    private static async Task<string?> PeriodAdjustmentErrorAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        PlatformPeriodAdjustmentInput input, CancellationToken ct)
    {
        var period = new DateOnly(input.PostingDate.Year, input.PostingDate.Month, 1);
        var status = await db.QuerySingleAsync<(bool Active, bool Duplicate)>(new CommandDefinition("""
            SELECT @Center='hq' OR EXISTS(SELECT 1 FROM community.district
                WHERE id::text=@Center AND document->>'active'='true'),
                EXISTS(SELECT 1 FROM platform_finance.period_adjustment a
                    WHERE a.center_key=@Center AND a.period=@period AND a.kind=@Kind AND a.auxiliary=@Auxiliary
                      AND NOT EXISTS(SELECT 1 FROM platform_finance.gl_voucher red WHERE red.reversed_voucher=a.voucher_id))
            """, new { input.Center, period, input.Kind, input.Auxiliary }, tx, cancellationToken: ct));
        if (!status.Active) return "所选责任中心不存在或已停用。";
        if (status.Duplicate) return "本月同一责任中心及辅助项目已有该业务的过账凭证。";
        if (input.Kind == "accrual") return null;

        var codes = input.Kind == "amortization" ? new[] { "1801" } : ["1601", "1602"];
        var asset = await db.QuerySingleAsync<(decimal Balance, DateOnly? Latest)>(new CommandDefinition("""
            SELECT COALESCE(sum(debit-credit),0),max(posting_date)
            FROM platform_finance.gl_posted_leg
            WHERE center_key=@Center AND account_code=ANY(@codes) AND trim(auxiliary)=@Auxiliary
            """, new { input.Center, codes, input.Auxiliary }, tx, cancellationToken: ct));
        if (asset.Latest > input.PostingDate) return "凭证日期早于该项目最近的资产业务日期，请按过账顺序处理。";
        return asset.Balance >= input.Amount ? null : "金额超过该责任中心和辅助项目的账面可用余额。";
    }
}
