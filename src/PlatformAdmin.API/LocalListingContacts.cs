using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private sealed record ListingContact(Guid Publisher, string Subject);

    internal async Task<ContactEntry> RequestListingContactAsync(Guid id, string actor, Guid person,
        string name, DateTimeOffset now, HttpContext context, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await RequireContactPersonAsync(db, tx, person, ct);
        var target = await db.QuerySingleOrDefaultAsync<ListingContact>(new CommandDefinition($"""
            SELECT l.publisher, l.publisher_subject AS Subject
            FROM local_commerce.listing l
            WHERE l.id=@id AND l.publisher_subject IS NOT NULL AND {LocalListings.PublicConditions}
            FOR SHARE OF l
            """, new { id, now }, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("此信息已停止公开或暂不可联系。", 404);
        if (target.Publisher == person || target.Subject == actor)
            throw new ShopRegistrationException("这是你发布的信息。", 409);
        var recipient = await PlatformMessageAccess.ResolveRecipientAsync("", context, target.Subject);
        return await RecordContactRequestAsync(db, tx, actor, person, name, target.Subject, target.Publisher,
            recipient.UserName, ct);
    }
}
