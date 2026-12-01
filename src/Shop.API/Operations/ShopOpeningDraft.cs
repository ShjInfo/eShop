using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static partial class ShopOpeningStockService
{
    // Drafts live in the tenant's existing append-only document history, never in live stock.
    private static async Task<ShopOpeningDraft?> ReadDraftAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct)
    {
        var json = await db.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT a.AfterJson::text FROM dbo.DocumentAudit a JOIN dbo.ShopInstance s ON s.Id=1 AND s.ShopInstanceKey=a.EntityId
            WHERE a.EntityType='InventoryOpeningDraft' AND a.Action='Save' ORDER BY a.Id DESC LIMIT 1
            """, transaction: tx, cancellationToken: ct));
        return json is null ? null : await AttachBridgeAsync(db,tx,JsonSerializer.Deserialize<ShopOpeningDraft>(json)!,ct);
    }

    private static async Task LockDraftAsync(NpgsqlConnection db, NpgsqlTransaction tx, CancellationToken ct)
    {
        var state = await db.QuerySingleOrDefaultAsync<DraftState>(new CommandDefinition(
            "SELECT IsActive,InventoryEnabled,WriteMode FROM dbo.ShopInstance WHERE Id=1 FOR UPDATE", transaction: tx, cancellationToken: ct));
        if (state is null || !state.IsActive) throw Conflict("店铺不可用。", "shop_disabled");
        if (state.InventoryEnabled) throw Conflict("本店已启用库存，请使用日常库存单据。", "inventory_already_enabled");
        if (state.WriteMode == 2) throw new ShopWritePausedException();
    }

    public static async Task<ShopOpeningDraft> GetDraftAsync(NpgsqlConnection db, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockDraftAsync(db, tx, ct);
        var existing = await ReadDraftAsync(db, tx, ct);
        var products = (await BuildPlanAsync(db, tx, ct)).Products.Values.Where(p => p.TrackInventory && !p.Deleted).OrderBy(p => p.Id);
        var stored = existing?.Lines.ToDictionary(l => l.ProductId);
        var lines = products.Select(p => new ShopOpeningDraftLine(p.Id, p.Name, p.StockQuantity, p.UnitCost,
            stored?.GetValueOrDefault(p.Id)?.Quantity, stored?.GetValueOrDefault(p.Id)?.UnitCost,
            stored?.GetValueOrDefault(p.Id)?.Confirmed ?? false)).ToArray();
        var draft = new ShopOpeningDraft(existing?.Revision ?? 0, existing?.OpeningDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)),
            existing?.WarehouseCode ?? "MAIN", lines, existing?.SavedAtUtc,await ReadFinanceAsync(db,tx,existing?.Finance,ct),existing?.Bridge);
        await tx.CommitAsync(ct);
        return draft;
    }

    public static async Task<ShopOpeningDraft> SaveDraftAsync(NpgsqlConnection db, ShopOpeningDraft? request, Guid actor, CancellationToken ct)
    {
        if (request is null || request.Lines is null || request.Lines.Count > 10000 ||
            request.OpeningDate < new DateOnly(2000,1,1) || request.OpeningDate > DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)) ||
            string.IsNullOrWhiteSpace(request.WarehouseCode) || request.WarehouseCode.Length > 30 || request.WarehouseCode.Any(char.IsControl))
            throw Invalid("请填写有效的启用日期、仓库和商品明细。");
        if (request.Lines.Any(l => l.Quantity < 0 || l.UnitCost < 0 || l.Quantity > 99999999999999m || l.UnitCost > 99999999999999m ||
            (l.Quantity.HasValue && decimal.Round(l.Quantity.Value,4) != l.Quantity) ||
            (l.UnitCost.HasValue && decimal.Round(l.UnitCost.Value,4) != l.UnitCost)))
            throw Invalid("数量、成本不能为负数，最多保留四位小数。");
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockDraftAsync(db, tx, ct);
        var old = await ReadDraftAsync(db, tx, ct);
        if ((old?.Revision ?? 0) != request.Revision) throw Conflict("草稿已被其他窗口更新，请刷新后再编辑。", "opening_draft_changed");
        if(request.Finance is null&&old?.Finance is not null)
            throw Conflict("当前草稿已包含财务期初，请使用新版开店向导，不能省略并覆盖财务明细。","opening_finance_incomplete");
        var products = (await BuildPlanAsync(db, tx, ct)).Products.Values.Where(p => p.TrackInventory && !p.Deleted).OrderBy(p => p.Id).ToArray();
        if (!products.Select(p => p.Id).Order().SequenceEqual(request.Lines.Select(l => l.ProductId).Order()))
            throw Conflict("商品列表已变更，请刷新并重新核对。", "opening_products_changed");
        await ResolveWarehouseAsync(db, tx, request.WarehouseCode.Trim(), ct);
        var inputs = request.Lines.ToDictionary(l => l.ProductId);
        var liveFinance=await ReadFinanceAsync(db,tx,null,ct);
        var finance=request.Finance is null?liveFinance:ValidateFinanceDraft(request.Finance);
        if(finance.Fingerprint!=liveFinance.Fingerprint||!finance.Funds.Select(f=>f.AccountId).Order().SequenceEqual(liveFinance.Funds.Select(f=>f.AccountId).Order()))
            throw Conflict("资金账户或已有款项已变化，请重新打开向导核对。","opening_finance_changed");
        finance=await ReadFinanceAsync(db,tx,finance,ct);
        finance=ValidateFinanceDraft(finance);
        var draft = new ShopOpeningDraft((old?.Revision ?? 0) + 1, request.OpeningDate, request.WarehouseCode.Trim(),
            products.Select(p => new ShopOpeningDraftLine(p.Id,p.Name,p.StockQuantity,p.UnitCost,
                inputs[p.Id].Quantity,inputs[p.Id].UnitCost,inputs[p.Id].Confirmed)).ToArray(),DateTimeOffset.UtcNow,finance);
        var key = await db.ExecuteScalarAsync<Guid>(new CommandDefinition("SELECT ShopInstanceKey FROM dbo.ShopInstance WHERE Id=1",transaction:tx,cancellationToken:ct));
        await ShopAuditWriter.WriteAsync(db,tx,"InventoryOpeningDraft",key,"Save",actor,null,draft,ct);
        await tx.CommitAsync(ct);
        return draft;
    }

    public static async Task<ShopOpeningResult> PreviewDraftAsync(NpgsqlConnection db, ShopOpeningRequest request, CancellationToken ct)
    {
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockDraftAsync(db,tx,ct);
        var draft = await ReadDraftAsync(db,tx,ct);
        if (draft is null || draft.Revision != request.DraftRevision) throw Conflict("请先保存最新草稿，再核对。", "opening_draft_changed");
        await ResolveWarehouseAsync(db,tx,draft.WarehouseCode,ct);
        var plan = ApplyDraft(await BuildPlanAsync(db,tx,ct),draft);
        await ValidateFinanceStateAsync(db,tx,draft,ct);
        var summary=SummarizeFinance(draft,plan.Lines.Sum(l=>l.Amount),true);
        await tx.CommitAsync(ct);
        return Summarize(plan,true) with {Finance=summary};
    }

    private static OpeningPlan ApplyDraft(OpeningPlan plan, ShopOpeningDraft draft)
    {
        var ids = plan.Products.Values.Where(p=>p.TrackInventory&&!p.Deleted).Select(p=>p.Id).Order();
        if (!ids.SequenceEqual(draft.Lines.Select(l=>l.ProductId).Order()))
            throw Conflict("商品列表已变更，请刷新草稿。", "opening_products_changed");
        var lines = new List<ShopOpeningLine>();
        foreach (var input in draft.Lines)
        {
            if (!input.Quantity.HasValue || !input.UnitCost.HasValue || !input.Confirmed)
                throw Conflict($"「{input.Name}」尚未完成实物盘点和成本确认；零库存也请明确填写0。", "opening_draft_incomplete");
            var reserved = plan.Reservations.Where(r=>r.ProductId==input.ProductId).Sum(r=>r.Quantity);
            if (input.Quantity < reserved) throw Conflict($"「{input.Name}」实存少于待发货预留，请核对订单。", "opening_draft_incomplete");
            var amount = decimal.Round(input.Quantity.Value * input.UnitCost.Value,4,MidpointRounding.AwayFromZero);
            if (amount > MaxInventoryValue) throw Invalid("期初金额超出范围。");
            var available = input.Quantity.Value-reserved;
            plan.Products[input.ProductId] = plan.Products[input.ProductId] with { StockQuantity=available,UnitCost=input.UnitCost.Value };
            if (input.Quantity != 0 || reserved != 0)
                lines.Add(new(input.ProductId,input.Name,available,reserved,input.Quantity.Value,reserved,input.UnitCost.Value,amount));
        }
        return plan with { Lines=lines.ToArray() };
    }
    private sealed record DraftState(bool IsActive, bool InventoryEnabled, short WriteMode);
}
