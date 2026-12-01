using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    internal async Task<Dictionary<int, ShopBusinessHours>> ReadBusinessHoursAsync(int[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        await using var db = new NpgsqlConnection(_connectionString);
        var rows = await db.QueryAsync<BusinessHoursRow>(new CommandDefinition(
            "SELECT shop_id ShopId,document::text Document,revision Revision FROM dbo.shop_business_hours WHERE shop_id=ANY(@ids)",
            new { ids }, cancellationToken: ct));
        return rows.ToDictionary(row => row.ShopId, row => Decode(row));
    }

    internal async Task<ShopBusinessStatus?> BusinessStatusAsync(int id, bool publicOnly, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        var shop = await db.QuerySingleOrDefaultAsync<BusinessShop>(new CommandDefinition("""
            SELECT s.IsOpen,s.IsDisabled FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid AND p.active AND NOT p.deleted
            WHERE s.id=@id AND (NOT @publicOnly OR (NOT s.isdisabled AND s.databaseprovisioningstatus=2 AND
                (SELECT a.status FROM dbo.shopapplication a WHERE a.shopid=s.id ORDER BY a.createdonutc DESC,a.id DESC LIMIT 1)=2))
            """, new { id, publicOnly }, cancellationToken: ct));
        if (shop is null) return null;
        var hours = await ReadBusinessHoursAsync([id], ct);
        return ShopBusinessClock.Evaluate(id, shop.IsOpen, shop.IsDisabled, hours.GetValueOrDefault(id) ?? ShopBusinessHours.Default, DateTimeOffset.UtcNow);
    }

    internal async Task<ShopBusinessHours> SaveBusinessHoursAsync(int id, ShopBusinessHours input, Guid owner,
        string actor, CancellationToken ct)
    {
        ShopBusinessClock.Validate(input);
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        // Serialize initial insert as well as updates; recheck owner and account state inside the transaction.
        var allowed = await db.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition("""
            SELECT NOT s.isdisabled AND p.active AND NOT p.deleted AND p.personguid=@owner
            FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid WHERE s.id=@id FOR UPDATE OF s,p
            """, new { id, owner }, tx, cancellationToken: ct));
        if (allowed != true) throw new ShopRegistrationException("无权修改本店作息。", 403);
        var revision = await db.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT revision FROM dbo.shop_business_hours WHERE shop_id=@id", new { id }, tx, cancellationToken: ct)) ?? 0;
        if (input.Revision != revision) throw new ShopRegistrationException("作息已被修改，请重新读取后再保存。", 409);
        var saved = input with { Revision = checked(revision + 1) };
        var document = JsonSerializer.Serialize(saved);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.shop_business_hours(shop_id,document,revision,updated_by)
            VALUES(@id,CAST(@document AS jsonb),@Revision,@actor)
            ON CONFLICT(shop_id) DO UPDATE SET document=excluded.document,revision=excluded.revision,
                updated_by=excluded.updated_by,updated_on_utc=now();
            INSERT INTO dbo.shop_business_hours_audit(shop_id,revision,document,actor)
            VALUES(@id,@Revision,CAST(@document AS jsonb),@actor);
            """, new { id, document, saved.Revision, actor }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return saved;
    }

    private static ShopBusinessHours Decode(BusinessHoursRow row) =>
        ShopBusinessClock.Validate(JsonSerializer.Deserialize<ShopBusinessHours>(row.Document)
            ?? throw new InvalidDataException("店铺作息数据无效。")) with { Revision = row.Revision };
    private sealed record BusinessHoursRow(int ShopId, string Document, long Revision);
    private sealed record BusinessShop(bool IsOpen, bool IsDisabled);
}
