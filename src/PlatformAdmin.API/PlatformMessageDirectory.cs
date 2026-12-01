using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    public async Task RecordMessagePresenceAsync(string subject, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PlatformMessagePresence(Subject, LastSeenUtc) VALUES(@subject, CURRENT_TIMESTAMP)
            ON CONFLICT(Subject) DO UPDATE SET LastSeenUtc=EXCLUDED.LastSeenUtc
            WHERE dbo.PlatformMessagePresence.LastSeenUtc < EXCLUDED.LastSeenUtc - INTERVAL '20 seconds';
            """, new { subject }, cancellationToken: ct));
    }

    public async Task<MessageDirectoryEntry[]> MessageDirectoryAsync(string subject, Guid person, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        var rows = await db.QueryAsync<MessageDirectoryEntry>(new CommandDefinition($"""
            WITH contacts AS (
                SELECT Id, CASE WHEN Sender=@subject THEN Recipient ELSE Sender END AS Peer,
                    CASE WHEN Sender=@subject THEN RecipientPerson ELSE SenderPerson END AS PeerPerson,
                    CASE WHEN Sender=@subject THEN RecipientName ELSE SenderName END AS Name
                FROM dbo.PlatformContactRequest
                WHERE State='Accepted' AND (Sender=@subject OR Recipient=@subject)
            ), received AS (
                SELECT Id, ThreadId, FromName, IsRead, CreatedOnUtc,
                    left(coalesce(nullif(btrim(Subject),''), nullif(btrim(Text),''), '信件'),120) AS Preview,
                    CASE WHEN StatusRevision IS NOT NULL THEN 'platform' ELSE FromSubject END AS Peer,
                    CASE WHEN StatusRevision IS NULL THEN FromPersonGuid END AS PeerPerson
                FROM dbo.PlatformPrivateMessage
                WHERE {RecipientSql} AND NOT IsDeletedByRecipient
            ), matched AS (
                SELECT m.*, c.Id AS ContactId, coalesce(c.Peer,m.Peer) AS Account,
                    coalesce('subject:' || c.Peer, 'subject:' || m.Peer,
                        'person:' || m.PeerPerson::text, 'notice:' || m.FromName) AS PeerKey
                FROM received m LEFT JOIN LATERAL (
                    SELECT c.Id,c.Peer FROM contacts c
                    WHERE c.Peer=m.Peer OR (m.Peer IS NULL AND c.PeerPerson=m.PeerPerson)
                    ORDER BY c.Id LIMIT 1
                ) c ON true
            ), latest AS (
                SELECT DISTINCT ON (PeerKey) ContactId, Account, ThreadId, FromName, Preview,
                    CreatedOnUtc, bool_or(NOT IsRead) OVER (PARTITION BY PeerKey) AS Unread
                FROM matched ORDER BY PeerKey,CreatedOnUtc DESC,Id DESC
            )
            SELECT coalesce(c.Id,m.ContactId) AS ContactId, m.ThreadId,
                coalesce(c.Name,m.FromName) AS Name, m.Preview, m.CreatedOnUtc AS MessageTimeUtc,
                p.LastSeenUtc, (coalesce(c.Peer,m.Account) IS NOT NULL
                    AND coalesce(c.Peer,m.Account) NOT IN ('platform','group-buying')) AS HasPresence,
                coalesce(m.Unread,false) AS Unread
            FROM contacts c FULL JOIN latest m ON m.ContactId=c.Id
            LEFT JOIN dbo.PlatformMessagePresence p ON p.Subject=coalesce(c.Peer,m.Account)
            ORDER BY m.CreatedOnUtc DESC NULLS LAST, coalesce(c.Name,m.FromName), coalesce(c.Id,m.ThreadId);
            """, new { subject, person }, cancellationToken: ct));
        // Only routing metadata is exposed before the paired device opens and decrypts the conversation.
        var pending=(await db.QueryAsync<PrivateMailDirectory>(new CommandDefinition("""
            SELECT m.ContactId,max(m.CreatedOnUtc) AS CreatedOnUtc
            FROM dbo.PlatformPrivateMailbox m JOIN dbo.PlatformContactRequest c ON c.Id=m.ContactId
            WHERE m.State='Queued' AND m.ExpiresOnUtc>clock_timestamp() AND c.State='Accepted'
              AND ((c.Sender=@subject AND c.SenderPerson=@person AND m.Sender=c.Recipient)
                OR (c.Recipient=@subject AND c.RecipientPerson=@person AND m.Sender=c.Sender))
            GROUP BY m.ContactId
            """,new {subject,person},cancellationToken:ct))).ToDictionary(x=>x.ContactId);
        return rows.Select(row=>row.ContactId is {} id&&pending.TryGetValue(id,out var mail)
            ? row with {Unread=true,Preview=mail.CreatedOnUtc>row.MessageTimeUtc.GetValueOrDefault()?"加密留言 · 待领取":row.Preview,
                MessageTimeUtc=mail.CreatedOnUtc>row.MessageTimeUtc.GetValueOrDefault()?mail.CreatedOnUtc:row.MessageTimeUtc,
                ThreadId=mail.CreatedOnUtc>row.MessageTimeUtc.GetValueOrDefault()?null:row.ThreadId}:row)
            .OrderByDescending(row=>row.MessageTimeUtc).ThenBy(row=>row.Name).ToArray();
    }
    private sealed record PrivateMailDirectory(Guid ContactId,DateTime CreatedOnUtc);
}
