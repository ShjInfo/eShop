using Dapper;
using Npgsql;

namespace eShop.Shop.API;

public static class ShopStaffAuthorization
{
    public static bool CanUsePos(string? role) => role is "Owner" or "Cashier";

    public static Task<bool> IsOwnerAsync(NpgsqlConnection db, Guid personId, CancellationToken ct) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (
                SELECT 1 FROM dbo.ShopInstance WHERE Id = 1 AND OwnerGlobalPersonId = @personId
            )
            """, new { personId }, cancellationToken: ct));

    public static Task<string?> GetRoleAsync(NpgsqlConnection db, Guid personId, CancellationToken ct, bool exposeCashier = false) =>
        db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT CASE WHEN s.OwnerGlobalPersonId=@personId THEN 'Owner'
                WHEN staff.Role IN ('Accountant','Warehouse','Purchaser') THEN staff.Role
                WHEN @exposeCashier AND staff.Role='Cashier' THEN staff.Role
                WHEN staff.Role IN ('Viewer','Cashier') THEN 'Viewer' END
            FROM dbo.ShopInstance s LEFT JOIN dbo.ShopStaff staff ON staff.GlobalPersonId=@personId AND staff.IsActive
            WHERE s.Id=1
            """, new { personId, exposeCashier }, cancellationToken: ct));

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
