using System.Text.Json;
using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private const string ContactPrefix = "jsh-contact:";
    private sealed record ContactCardRow(Guid Id, string Subject, Guid Person, string Name, DateTime ExpiresOnUtc);
    private sealed record ContactRequestRow(Guid Id, string Sender, string Recipient, Guid SenderPerson, Guid? RecipientPerson,
        string SenderName, string RecipientName, string State, DateTime UpdatedOnUtc);

    private const string ContactRequestColumns =
        "Id,Sender,Recipient,SenderPerson,RecipientPerson,SenderName,RecipientName,State,UpdatedOnUtc";

    private static async Task<ContactRequestRow> RequireAcceptedContactAsync(NpgsqlConnection db, NpgsqlTransaction? tx,
        Guid id, string actor, Guid person, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<ContactRequestRow>(new CommandDefinition($"""
            SELECT {ContactRequestColumns} FROM dbo.PlatformContactRequest
            WHERE Id=@id AND State='Accepted' AND
            ((Sender=@actor AND SenderPerson=@person) OR (Recipient=@actor AND RecipientPerson=@person))
            """, new {id, actor, person}, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("未找到已同意的联系人。", 404);
        await RequireContactPersonAsync(db, tx, row.SenderPerson, ct);
        await RequireContactPersonAsync(db, tx, row.RecipientPerson!.Value, ct);
        return row;
    }

    private static async Task RequireContactPersonAsync(NpgsqlConnection db, NpgsqlTransaction? tx, Guid person, CancellationToken ct)
    {
        // Identity authorizes registered accounts. A local Person row exists only for certain platform roles.
        if (person == Guid.Empty || await db.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS(SELECT 1 FROM dbo.Person WHERE PersonGuid=@person AND (NOT Active OR Deleted))",
            new {person}, tx, cancellationToken: ct)))
            throw new ShopRegistrationException("名片对应的客户账号当前不可用。", 409);
    }

    private static async Task<ContactCardRow> CreateContactCardAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        string actor, Guid person, string name, CancellationToken ct)
    {
        await RequireContactPersonAsync(db, tx, person, ct);
        var card = new ContactCardRow(Guid.NewGuid(), actor, person, name, DateTime.UtcNow.AddMinutes(15));
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PlatformContactCard(Id,Subject,Person,Name,ExpiresOnUtc)
            VALUES(@Id,@Subject,@Person,@Name,@ExpiresOnUtc)
            """, card, tx, cancellationToken: ct));
        return card;
    }

    public async Task<ContactCode> IssueContactCardAsync(string actor, Guid person, string name, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockApplicationAsync(db, tx, "contact-card:" + actor, ct);
        await RequireContactPersonAsync(db, tx, person, ct);
        await db.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.PlatformContactCard WHERE Subject=@actor AND ExpiresOnUtc<=clock_timestamp()",
            new {actor}, tx, cancellationToken: ct));
        var card = await db.QueryFirstOrDefaultAsync<ContactCardRow>(new CommandDefinition("""
            SELECT Id,Subject,Person,Name,ExpiresOnUtc FROM dbo.PlatformContactCard
            WHERE Subject=@actor AND Person=@person AND ExpiresOnUtc>clock_timestamp()+interval '1 minute'
            ORDER BY ExpiresOnUtc DESC LIMIT 1
            """, new {actor, person}, tx, cancellationToken: ct));
        card ??= await CreateContactCardAsync(db, tx, actor, person, name, ct);
        await tx.CommitAsync(ct);
        var origin=configuration["ContactInvites:PublicBaseUrl"];
        if(string.IsNullOrWhiteSpace(origin))origin=configuration["SelfHosting:PublicUrl"];
        return new(ContactPrefix + card.Id.ToString("D"), card.Name, DateTime.SpecifyKind(card.ExpiresOnUtc,DateTimeKind.Utc))
        {InviteUrl=string.IsNullOrWhiteSpace(origin)?null:ContactInvitations.Link(origin,card.Id,true)};
    }

    private static async Task<ContactCardRow> ResolveContactCardAsync(NpgsqlConnection db, NpgsqlTransaction? tx,
        string? code, string actor, CancellationToken ct)
    {
        if(!ContactInvitations.TryCode(code,out var normalized))throw new ShopRegistrationException("请使用有效的平台名片码或邀请链接。",400);
        var id=ContactInvitations.Id(normalized);
        var row = await db.QuerySingleOrDefaultAsync<ContactCardRow>(new CommandDefinition("""
            SELECT c.Id,c.Subject,c.Person,c.Name,c.ExpiresOnUtc FROM dbo.PlatformContactCard c
            WHERE c.Id=@id AND c.ExpiresOnUtc>clock_timestamp()
            """, new {id}, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("名片已过期或不属于当前账号，请让对方重新分享。", 404);
        if (row.Subject == actor) throw new ShopRegistrationException("这是你自己的名片。", 400);
        await RequireContactPersonAsync(db, tx, row.Person, ct);
        return row;
    }

    public async Task<ContactCode> PreviewContactCardAsync(string code, string actor, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        var card = await ResolveContactCardAsync(db, null, code, actor, ct);
        return new(ContactPrefix+card.Id.ToString("D"), card.Name, DateTime.SpecifyKind(card.ExpiresOnUtc,DateTimeKind.Utc));
    }

    public async Task<ContactInvitePreview?> PublicContactInvitationAsync(Guid id,CancellationToken ct)
    {
        try{await using var db=new NpgsqlConnection(_connectionString);var row=await ResolveContactCardAsync(db,null,ContactPrefix+id.ToString("D"),"",ct);
            return new(row.Name,DateTime.SpecifyKind(row.ExpiresOnUtc,DateTimeKind.Utc));}
        catch(ShopRegistrationException error)when(error.StatusCode is 400 or 404 or 409){return null;}
    }

    private static ContactEntry ToContactEntry(ContactRequestRow row, string actor)
    {
        var incoming = row.Recipient == actor;
        return new(row.Id, incoming ? row.SenderName : row.RecipientName, incoming, row.State) { UpdatedOnUtc = DateTime.SpecifyKind(row.UpdatedOnUtc,DateTimeKind.Utc) };
    }

    public async Task<ContactEntry[]> ContactsAsync(string actor, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        var rows = await db.QueryAsync<ContactRequestRow>(new CommandDefinition(
            $"SELECT {ContactRequestColumns} FROM dbo.PlatformContactRequest WHERE Sender=@actor OR Recipient=@actor ORDER BY UpdatedOnUtc DESC",
            new {actor}, cancellationToken: ct));
        return rows.Select(row => ToContactEntry(row, actor)).ToArray();
    }

    public async Task<ContactEntry> RequestContactAsync(string code, string actor, Guid person, string name, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await RequireContactPersonAsync(db, tx, person, ct);
        var card = await ResolveContactCardAsync(db, tx, code, actor, ct);
        return await RecordContactRequestAsync(db, tx, actor, person, name, card.Subject, card.Person, card.Name, ct);
    }

    public async Task<ContactEntry> ShareContactAsync(string actor, Guid person, string name, string target, string targetName, CancellationToken ct)
    {
        if (actor == target) throw new ShopRegistrationException("不能向自己发送名片。", 400);
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await RequireContactPersonAsync(db, tx, person, ct);
        return await RecordContactRequestAsync(db, tx, actor, person, name, target, null, targetName, ct);
    }

    private static async Task<ContactEntry> RecordContactRequestAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        string actor, Guid person, string name, string target, Guid? targetPerson, string targetName, CancellationToken ct)
    {
        var pair = new[] {actor, target};
        Array.Sort(pair, StringComparer.Ordinal);
        await LockApplicationAsync(db, tx, "contact-sender:" + actor, ct);
        await LockApplicationAsync(db, tx, "contact-pair:" + JsonSerializer.Serialize(pair), ct);
        var row = await db.QuerySingleOrDefaultAsync<ContactRequestRow>(new CommandDefinition($"""
            SELECT {ContactRequestColumns} FROM dbo.PlatformContactRequest
            WHERE (Sender=@actor AND Recipient=@target) OR (Sender=@target AND Recipient=@actor) FOR UPDATE
            """, new {actor, target}, tx, cancellationToken: ct));
        if (row is not null && (row.State != "Declined" || row.UpdatedOnUtc > DateTime.UtcNow.AddDays(-1)))
        {
            await tx.CommitAsync(ct);
            return ToContactEntry(row, actor);
        }
        var recent = await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM dbo.PlatformContactRequest
            WHERE Sender=@actor AND State='Pending' AND UpdatedOnUtc>clock_timestamp()-interval '1 day'
            """, new {actor}, tx, cancellationToken: ct));
        if (recent >= 20)
            throw new ShopRegistrationException("近期有较多添加申请等待处理，请稍后再试。", 429);
        var id = row?.Id ?? Guid.NewGuid();
        row = await db.QuerySingleAsync<ContactRequestRow>(new CommandDefinition($"""
            INSERT INTO dbo.PlatformContactRequest(Id,Sender,Recipient,SenderPerson,RecipientPerson,SenderName,RecipientName)
            VALUES(@id,@actor,@target,@person,@targetPerson,@name,@targetName)
            ON CONFLICT(Id) DO UPDATE SET Sender=excluded.Sender,Recipient=excluded.Recipient,SenderPerson=excluded.SenderPerson,
            RecipientPerson=excluded.RecipientPerson,SenderName=excluded.SenderName,RecipientName=excluded.RecipientName,
            State='Pending',UpdatedOnUtc=clock_timestamp()
            RETURNING {ContactRequestColumns}
            """, new {id, actor, target, person, targetPerson, name, targetName}, tx, cancellationToken: ct));
        await NotifyContactsAsync(db, tx, row, ct);
        await tx.CommitAsync(ct);
        return ToContactEntry(row, actor);
    }

    public async Task<ContactEntry> DecideContactAsync(ContactDecision decision, string actor, Guid person, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var row = await db.QuerySingleOrDefaultAsync<ContactRequestRow>(new CommandDefinition($"""
            SELECT {ContactRequestColumns} FROM dbo.PlatformContactRequest
            WHERE Id=@Id AND Recipient=@actor AND (RecipientPerson=@person OR RecipientPerson IS NULL) FOR UPDATE
            """, new {decision.Id, actor, person}, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("未找到发给当前账号的添加申请。", 404);
        if (row.State != "Pending") return ToContactEntry(row, actor);

        if (decision.Accept)
        {
            await RequireContactPersonAsync(db, tx, row.SenderPerson, ct);
            await RequireContactPersonAsync(db, tx, person, ct);
        }
        var state = decision.Accept ? "Accepted" : "Declined";
        await db.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.PlatformContactRequest SET State=@state,RecipientPerson=@person,UpdatedOnUtc=clock_timestamp()
            WHERE Id=@Id
            """, new {row.Id, state, person}, tx, cancellationToken: ct));
        await NotifyContactsAsync(db, tx, row, ct);
        await tx.CommitAsync(ct);
        return ToContactEntry(row with {State = state}, actor);
    }

    private static Task NotifyContactsAsync(NpgsqlConnection db, NpgsqlTransaction tx, ContactRequestRow row, CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("SELECT pg_notify('platform_chat_changed',@payload)",
            new {payload = JsonSerializer.Serialize(new {from = row.Sender, to = row.Recipient})}, tx, cancellationToken: ct));
}
