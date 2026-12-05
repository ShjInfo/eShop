using System.Text.Json;
using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private sealed record ExcerptRow(Guid Id, string Initiator, string Digest, int Count, string State,
        DateTime RequestedOnUtc, DateTime? ConfirmedOnUtc,string? OrderScope);
    private const string ExcerptColumns = "Id,Initiator,Digest,Count,State,RequestedOnUtc,ConfirmedOnUtc,OrderScope::text AS OrderScope";
    private static bool ExcerptExpired(ExcerptRow row) => row.RequestedOnUtc <= DateTime.UtcNow.AddDays(-7);
    private static ChatExcerptCase ExcerptView(ExcerptRow row, string actor) => new(row.Id, row.Digest, row.Count,
        row.Initiator == actor, row.State == "Pending" && ExcerptExpired(row) ? "Expired" : row.State,
        row.RequestedOnUtc, row.ConfirmedOnUtc) { Order=ReadOrderWitnessScope(row.OrderScope) };

    // The endpoint additionally verifies paired devices. Repository callers must also be participants.
    private static async Task RequireExcerptContactAsync(NpgsqlConnection db,NpgsqlTransaction? tx,Guid contact,string actor,CancellationToken ct)
    {
        var person=await db.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition("""
            SELECT CASE WHEN Sender=@actor THEN SenderPerson ELSE RecipientPerson END
            FROM dbo.PlatformContactRequest WHERE Id=@contact AND State='Accepted' AND (Sender=@actor OR Recipient=@actor)
            """,new{contact,actor},tx,cancellationToken:ct));
        if(person is null)throw new ShopRegistrationException("未找到已同意的联系人。",404);
        await RequireAcceptedContactAsync(db,tx,contact,actor,person.Value,ct);
    }
    public async Task<ChatExcerptCase[]> ChatExcerptCasesAsync(Guid contact, string actor, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await RequireExcerptContactAsync(db,null,contact,actor,ct);
        var rows = await db.QueryAsync<ExcerptRow>(new CommandDefinition($"""
            SELECT {ExcerptColumns} FROM dbo.PlatformChatExcerptWitness WHERE ContactId=@contact
            ORDER BY (State='Pending' AND RequestedOnUtc>clock_timestamp()-interval '7 days') DESC, RequestedOnUtc DESC LIMIT 100
            """, new { contact }, cancellationToken: ct));
        return rows.Select(row => ExcerptView(row, actor)).ToArray();
    }

    public async Task<ChatExcerptCase> StartChatExcerptAsync(Guid contact, string actor, ChatExcerptStart input, CancellationToken ct)
    {
        var digest = input.Digest?.ToUpperInvariant();
        if (input.Id == Guid.Empty || digest is not { Length: 64 } || !digest.All(char.IsAsciiHexDigit) ||
            input.Count is < 1 or > ChatExcerptWitness.MaxLines)
            throw new ShopRegistrationException("片段指纹或消息条数无效。", 400);
        var orderScope=WriteOrderWitnessScope(input.Order);
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await RequireExcerptContactAsync(db,tx,contact,actor,ct);
        await LockApplicationAsync(db, tx, "chat-excerpt:" + contact, ct);
        var existing = await db.QuerySingleOrDefaultAsync<ExcerptRow>(new CommandDefinition($"""
            SELECT {ExcerptColumns} FROM dbo.PlatformChatExcerptWitness WHERE ContactId=@contact AND Id=@Id
            """, new { contact, input.Id }, tx, cancellationToken: ct));
        if (existing is not null)
        {
            if (existing.Initiator != actor || existing.Digest != digest || existing.Count != input.Count
                ||ReadOrderWitnessScope(existing.OrderScope)!=input.Order)
                throw new ShopRegistrationException("此见证编号已使用，请重新发起。", 409);
            return ExcerptView(existing, actor);
        }
        var pending = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM dbo.PlatformChatExcerptWitness WHERE ContactId=@contact AND Initiator=@actor
            AND State='Pending' AND RequestedOnUtc>clock_timestamp()-interval '7 days'
            """, new { contact, actor }, tx, cancellationToken: ct));
        if (pending >= 5) throw new ShopRegistrationException("已有 5 条待确认的片段，请先处理已有申请。", 429);
        var row = await db.QuerySingleOrDefaultAsync<ExcerptRow>(new CommandDefinition($"""
            INSERT INTO dbo.PlatformChatExcerptWitness(Id,ContactId,Initiator,Digest,Count,OrderScope)
            VALUES(@Id,@contact,@actor,@digest,@Count,CAST(@orderScope AS jsonb)) ON CONFLICT(Id) DO NOTHING RETURNING {ExcerptColumns}
            """, new { input.Id, contact, actor, digest, input.Count,orderScope }, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("此见证编号已使用，请重新发起。", 409);
        await tx.CommitAsync(ct);
        return ExcerptView(row, actor);
    }

    public async Task<ChatExcerptCase> DecideChatExcerptAsync(Guid contact, string actor, string action,
        ChatExcerptDecision input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await RequireExcerptContactAsync(db,tx,contact,actor,ct);
        var row = await FindExcerptAsync(db, tx, contact, input.Id, ct);
        if ((row.Initiator == actor) != (action == "withdraw"))
            throw new ShopRegistrationException("只有指定的一方可执行这个操作。", 403);
        var next = action switch
        {
            "confirm" => "Witnessed", "decline" => "Declined", "withdraw" => "Withdrawn",
            _ => throw new ShopRegistrationException("未知的见证操作。", 400)
        };
        string? excerpt = null;
        if (next == "Witnessed")
        {
            var lines = input.Lines ?? [];
            string digest;
            try { digest = ChatExcerptWitness.Digest(contact, row.Id, lines); }
            catch (ArgumentException error) { throw new ShopRegistrationException(error.Message, 400); }
            if (digest != row.Digest || lines.Length != row.Count)
                throw new ShopRegistrationException("这段对话与发起人确认的片段不一致，未保存。", 409);
            await RequireWitnessStorageAsync(db,tx,ct);
            excerpt = ProtectExcerpt(contact,row.Id,lines);
        }
        if (row.State == next) return ExcerptView(row, actor);
        if (row.State != "Pending" || ExcerptExpired(row))
            throw new ShopRegistrationException("这条见证申请已处理或已过期。", 409);
        row = await db.QuerySingleAsync<ExcerptRow>(new CommandDefinition($"""
            UPDATE dbo.PlatformChatExcerptWitness SET State=@next, Excerpt=CAST(@excerpt AS jsonb),StorageVersion=CASE WHEN @next='Witnessed' THEN 1 ELSE 0 END,
              ConfirmedBy=CASE WHEN @next='Witnessed' THEN @actor ELSE NULL END,
              ConfirmedOnUtc=CASE WHEN @next='Witnessed' THEN clock_timestamp() ELSE NULL END
            WHERE Id=@Id RETURNING {ExcerptColumns}
            """, new { row.Id, next, actor, excerpt }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return ExcerptView(row, actor);
    }

    public async Task<ChatExcerptReceipt> ChatExcerptReceiptAsync(Guid contact, string actor, Guid id, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await RequireExcerptContactAsync(db,null,contact,actor,ct);
        var row = await FindExcerptAsync(db, null, contact, id, ct);
        if (row.State != "Witnessed") throw new ShopRegistrationException("片段尚未完成双方确认。", 409);
        var stored = await db.QuerySingleAsync<StoredExcerpt>(new CommandDefinition("""
            SELECT Id,ContactId,Digest,Count,Excerpt::text Excerpt,StorageVersion FROM dbo.PlatformChatExcerptWitness WHERE Id=@id AND ContactId=@contact
            """, new { id, contact }, cancellationToken: ct));
        return new(ExcerptView(row, actor), ReadExcerpt(contact,id,row.Digest,row.Count,stored.Excerpt,stored.StorageVersion));
    }

    private static async Task<ExcerptRow> FindExcerptAsync(NpgsqlConnection db, NpgsqlTransaction? tx,
        Guid contact, Guid id, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<ExcerptRow>(new CommandDefinition(
            $"SELECT {ExcerptColumns} FROM dbo.PlatformChatExcerptWitness WHERE Id=@id AND ContactId=@contact" +
            (tx is null ? "" : " FOR UPDATE"), new { id, contact }, tx, cancellationToken: ct))
        ?? throw new ShopRegistrationException("未找到这条聊天片段见证。", 404);
}
