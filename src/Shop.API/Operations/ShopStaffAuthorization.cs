using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopStaffAuthorization
{
    public static bool CanUsePos(string? role) => role is "Owner" or "Cashier";

    internal const string Cashier = "pos.cashier";
    internal const string Refund = "pos.refund";
    internal const string PriceOverride = "pos.price_override";
    internal const string Close = "pos.close";
    private static readonly string[] AllPosPermissions = [Cashier, Refund, PriceOverride, Close];

    internal static async Task<string[]> PosPermissionsAsync(NpgsqlConnection db, Guid actor, string? role, CancellationToken ct)
    {
        if (role == "Owner")
            return AllPosPermissions;
        if (role != "Cashier")
            return [];
        var grants = await db.QueryAsync<string>(new CommandDefinition("""
            SELECT p.permission FROM shop.staff_permission p JOIN dbo.ShopInstance s ON s.GlobalShopId=p.shop_id
            WHERE s.Id=1 AND p.user_id=@actor ORDER BY p.permission
            """, new { actor }, cancellationToken: ct));
        return [Cashier, .. grants];
    }

    internal static async Task<PosStaffPermissionRow[]> ListPosStaffAsync(NpgsqlConnection db, Guid owner, CancellationToken ct)
    {
        var staff = await db.QueryAsync<StaffPermissionDbRow>(new CommandDefinition("""
            SELECT GlobalPersonId UserId, DisplayName, Role, ARRAY(
                SELECT p.permission FROM shop.staff_permission p
                WHERE p.shop_id=s.GlobalShopId AND p.user_id=t.GlobalPersonId AND t.Role='Cashier'
                ORDER BY p.permission) Permissions
            FROM dbo.ShopStaff t CROSS JOIN dbo.ShopInstance s
            WHERE s.Id=1 AND t.IsActive AND t.GlobalPersonId<>@owner ORDER BY t.GlobalPersonId
            """, new { owner }, cancellationToken: ct));
        return [new(owner, null, "Owner", AllPosPermissions), .. staff.Select(row => new PosStaffPermissionRow(row.UserId, row.DisplayName, row.Role,
            row.Role == "Cashier" ? [Cashier, .. row.Permissions.Cast<string>()] : []))];
    }

    internal static async Task<PosStaffPermissionRow> SetPosPermissionsAsync(NpgsqlConnection db, int shopId, Guid actor,
        Guid target, string[]? permissions, CancellationToken ct)
    {
        if (permissions is null || permissions.Any(permission => !AllPosPermissions.Contains(permission, StringComparer.Ordinal)))
            throw new ShopOperationException("权限点无效。", 400);
        await using var tx = await db.BeginTransactionAsync(ct);
        await ShopOperationGate.EnsureWritableAsync(db, tx, ct);
        var member = await db.QuerySingleOrDefaultAsync<StaffMember>(new CommandDefinition("""
            SELECT GlobalPersonId UserId, DisplayName, Role
            FROM dbo.ShopStaff WHERE GlobalPersonId=@target AND IsActive FOR UPDATE
            """, new { target }, tx, cancellationToken: ct));
        if (target == actor || member?.Role != "Cashier")
        {
            await WritePosAuditAsync(db, tx, shopId, actor, target, "Denied", "staff.permissions", "PUT staff permissions", null, null, ct);
            await tx.CommitAsync(ct);
            throw new ShopOperationException("只能修改本店在职收银员权限。", 403, "forbidden");
        }

        var before = (await db.QueryAsync<string>(new CommandDefinition("""
            SELECT permission FROM shop.staff_permission WHERE shop_id=@shopId AND user_id=@target
            """, new { shopId, target }, tx, cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);
        var desired = permissions.Where(permission => permission != Cashier).ToHashSet(StringComparer.Ordinal);
        foreach (var permission in before.Except(desired, StringComparer.Ordinal))
        {
            await db.ExecuteAsync(new CommandDefinition("""
                DELETE FROM shop.staff_permission WHERE shop_id=@shopId AND user_id=@target AND permission=@permission
                """, new { shopId, target, permission }, tx, cancellationToken: ct));
            await WritePosAuditAsync(db, tx, shopId, actor, target, "Revoke", permission, "PUT staff permissions", true, false, ct);
        }
        foreach (var permission in desired.Except(before, StringComparer.Ordinal))
        {
            await db.ExecuteAsync(new CommandDefinition("""
                INSERT INTO shop.staff_permission(shop_id,user_id,permission,granted_by)
                VALUES(@shopId,@target,@permission,@actor)
                """, new { shopId, target, permission, actor }, tx, cancellationToken: ct));
            await WritePosAuditAsync(db, tx, shopId, actor, target, "Grant", permission, "PUT staff permissions", false, true, ct);
        }
        await tx.CommitAsync(ct);
        return new(member.UserId, member.DisplayName, member.Role, [Cashier, .. desired.Order(StringComparer.Ordinal)]);
    }

    internal static async Task AuditPosDeniedAsync(NpgsqlConnection db, Guid actor, Guid target, string permission, string endpoint,
        CancellationToken ct, int? requestedShopId = null)
    {
        var shopId = await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT GlobalShopId FROM dbo.ShopInstance WHERE Id=1", cancellationToken: ct));
        await using var tx = await db.BeginTransactionAsync(ct);
        await WritePosAuditAsync(db, tx, requestedShopId ?? shopId, actor, target, "Denied", permission, endpoint, null, null, ct);
        await tx.CommitAsync(ct);
    }

    private sealed record StaffPermissionDbRow(Guid UserId, string? DisplayName, string Role, Array Permissions);
    private sealed record StaffMember(Guid UserId, string? DisplayName, string Role);

    private static Task WritePosAuditAsync(NpgsqlConnection db, NpgsqlTransaction tx, int shopId, Guid actor, Guid target,
        string action, string permission, string endpoint, bool? before, bool? after, CancellationToken ct) =>
        ShopAuditWriter.WriteAsync(db, tx, "StaffPermission", target, action, actor,
            before.HasValue ? new { granted = before.Value } : null,
            new { shopId, target, permission, endpoint, granted = after }, ct);

    public static Task<bool> IsOwnerAsync(NpgsqlConnection db, Guid personId, CancellationToken ct) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (
                SELECT 1 FROM dbo.ShopInstance WHERE Id = 1 AND OwnerGlobalPersonId = @personId
            )
            """, new { personId }, cancellationToken: ct));

    public static Task<string?> GetRoleAsync(NpgsqlConnection db, Guid personId, CancellationToken ct, bool exposeCashier = false,
        NpgsqlTransaction? tx = null) =>
        db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT CASE WHEN s.OwnerGlobalPersonId=@personId THEN 'Owner'
                WHEN staff.Role IN ('Accountant','Warehouse','Purchaser') THEN staff.Role
                WHEN @exposeCashier AND staff.Role='Cashier' THEN staff.Role
                WHEN staff.Role IN ('Viewer','Cashier') THEN 'Viewer' END
            FROM dbo.ShopInstance s LEFT JOIN dbo.ShopStaff staff ON staff.GlobalPersonId=@personId AND staff.IsActive
            WHERE s.Id=1
            """, new { personId, exposeCashier }, transaction: tx, cancellationToken: ct));

    public static Task<bool> HasRoleAsync(NpgsqlConnection db, Guid personId, string role, CancellationToken ct) =>
        role switch
        {
            "Owner" => IsOwnerAsync(db, personId, ct),
            "Viewer" => db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (
                    SELECT 1 FROM dbo.ShopInstance s
                    WHERE s.Id = 1 AND (s.OwnerGlobalPersonId = @personId OR EXISTS (
                        SELECT 1 FROM dbo.ShopStaff staff
                        WHERE staff.GlobalPersonId = @personId AND staff.IsActive
                          AND staff.Role IN ('Viewer', 'Accountant', 'Warehouse', 'Purchaser', 'Cashier')
                    ))
                )
                """, new { personId }, cancellationToken: ct)),
            _ => Task.FromResult(false)
        };
}
