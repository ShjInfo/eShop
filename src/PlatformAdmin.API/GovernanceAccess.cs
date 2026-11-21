using System.Security.Claims;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal static class GovernanceAccess
{
    internal sealed record Shop(int Id, string Name);
    internal static string Subject(ClaimsPrincipal user) => user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    internal static bool Registered(ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true &&
        user.IsInRole("Registered") && !user.IsInRole("Guests") && Subject(user).Length > 0;
    internal static bool Admin(ClaimsPrincipal user) => user.IsInRole("PlatformAdministrators") || user.IsInRole("Administrators");
    internal static bool LedgerReader(ClaimsPrincipal user) => Admin(user) || user.IsInRole("Investors") || user.IsInRole("PlatformLedgerReaders");

    internal static async Task<Shop?> OwnedShopAsync(ClaimsPrincipal user, NpgsqlConnection db, NpgsqlTransaction? tx,
        int? shopId, CancellationToken ct)
    {
        if (!Registered(user) || !user.IsInRole("ShopAdministrator") || shopId is <= 0) return null;
        var shops = (await db.QueryAsync<Shop>(new CommandDefinition("""
            SELECT s.id,s.name FROM dbo.shop s JOIN dbo.person p ON p.id=s.ownerid
            WHERE NOT s.isdisabled AND p.active AND NOT p.deleted AND (@shopId IS NULL OR s.id=@shopId)
              AND COALESCE(NULLIF(s.ownersubject,''),(SELECT a.applicantsubject FROM dbo.shopapplication a
                WHERE a.shopid=s.id AND a.status IN (1,2) ORDER BY a.createdonutc DESC LIMIT 1))=@subject
            ORDER BY s.id LIMIT 2 FOR SHARE OF s,p
            """, new { shopId, subject = Subject(user) }, tx, cancellationToken: ct))).AsList();
        return shops.Count == 1 ? shops[0] : null;
    }

    internal static async Task<bool> CanReadAsync(ClaimsPrincipal user, NpgsqlConnection db, NpgsqlTransaction? tx,
        bool ledger, CancellationToken ct) => Registered(user) &&
        ((ledger ? LedgerReader(user) : Admin(user)) || await OwnedShopAsync(user, db, tx, null, ct) is not null);
}
