using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private sealed record WitnessRow(Guid Id, string Initiator, string Digest, string State, DateTime RequestedOnUtc, DateTime? CompletedOnUtc,
        string? OrderScope);
    private const string WitnessColumns = "Id,Initiator,Digest,State,RequestedOnUtc,CompletedOnUtc,OrderScope::text AS OrderScope";
    private static bool Expired(WitnessRow row) => row.RequestedOnUtc <= DateTime.UtcNow.AddDays(-7);
    private static WitnessCase WitnessView(WitnessRow row, string actor) =>
        new(row.Id, row.Digest, row.Initiator == actor, row.State == "Pending" && Expired(row) ? "Expired" : row.State,
            row.RequestedOnUtc, row.CompletedOnUtc) { Order=ReadOrderWitnessScope(row.OrderScope) };

    public async Task<WitnessCase[]> WitnessCasesAsync(Guid contact, string actor, Guid person, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await RequireAcceptedContactAsync(db, null, contact, actor, person, ct);
        var rows = await db.QueryAsync<WitnessRow>(new CommandDefinition(
            $"SELECT {WitnessColumns} FROM dbo.PlatformContractWitness WHERE ContactId=@contact ORDER BY RequestedOnUtc DESC",
            new {contact}, cancellationToken: ct));
        return rows.Select(row => WitnessView(row, actor)).ToArray();
    }

    public async Task<WitnessCase> StartWitnessAsync(Guid contact, WitnessStart input, string actor, Guid person, CancellationToken ct)
    {
        var digest = input.Digest?.ToUpperInvariant();
        if (digest is not {Length: 64} || !digest.All(char.IsAsciiHexDigit))
            throw new ShopRegistrationException("合约指纹格式无效。", 400);
        var orderScope=WriteOrderWitnessScope(input.Order);
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await RequireAcceptedContactAsync(db, tx, contact, actor, person, ct);
        await LockApplicationAsync(db, tx, "witness:" + contact, ct);
        var pending = (await db.QueryAsync<WitnessRow>(new CommandDefinition($"""
            SELECT {WitnessColumns} FROM dbo.PlatformContractWitness
            WHERE ContactId=@contact AND Initiator=@actor AND State='Pending'
            AND RequestedOnUtc>clock_timestamp()-interval '7 days'
            """, new {contact, actor}, tx, cancellationToken: ct))).ToArray();
        var row = pending.FirstOrDefault(x => x.Digest == digest&&ReadOrderWitnessScope(x.OrderScope)==input.Order);
        if (row is not null) return WitnessView(row, actor);
        if (pending.Length >= 5) throw new ShopRegistrationException("待确认的合约较多，请先处理已有申请。", 429);
        row = await db.QuerySingleAsync<WitnessRow>(new CommandDefinition($"""
            INSERT INTO dbo.PlatformContractWitness(Id,ContactId,Initiator,Digest,OrderScope)
            VALUES(@id,@contact,@actor,@digest,CAST(@orderScope AS jsonb)) RETURNING {WitnessColumns}
            """, new {id = Guid.NewGuid(), contact, actor, digest, orderScope}, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return WitnessView(row, actor);
    }

    private static async Task<WitnessRow> FindWitnessAsync(NpgsqlConnection db, NpgsqlTransaction? tx,
        Guid contact, Guid id, CancellationToken ct) =>
        await db.QuerySingleOrDefaultAsync<WitnessRow>(new CommandDefinition(
            $"SELECT {WitnessColumns} FROM dbo.PlatformContractWitness WHERE Id=@id AND ContactId=@contact" +
            (tx is null ? "" : " FOR UPDATE"), new {contact, id}, tx, cancellationToken: ct))
            ?? throw new ShopRegistrationException("未找到此合约见证。", 404);

    public async Task<WitnessCase> DecideWitnessAsync(Guid contact, WitnessDecision input, string actor, Guid person, CancellationToken ct)
    {
        if (input.Action is not ("confirm" or "decline" or "withdraw"))
            throw new ShopRegistrationException("未知的见证操作。", 400);
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await RequireAcceptedContactAsync(db, tx, contact, actor, person, ct);
        var row = await FindWitnessAsync(db, tx, contact, input.Id, ct);
        if ((row.Initiator == actor) != (input.Action == "withdraw"))
            throw new ShopRegistrationException("只有指定的一方可执行这个操作。", 403);
        var state = input.Action switch {"confirm" => "Witnessed", "decline" => "Declined", _ => "Withdrawn"};
        if (row.State == state) return WitnessView(row, actor);
        if (row.State != "Pending" || Expired(row))
            throw new ShopRegistrationException("此次见证已处理或已过期。", 409);
        if (state == "Witnessed")
        {
            var files = input.Files ?? [];
            string digest;
            try { digest = WitnessDocument.Digest(files); }
            catch (ArgumentException error) { throw new ShopRegistrationException(error.Message, 400); }
            if (digest != row.Digest)
                throw new ShopRegistrationException("文件与发起方确认的版本不一致，未保存正文或附件。", 409);
            await RequireWitnessStorageAsync(db,tx,ct);
            for (var index = 0; index < files.Length; index++)
            {
                var file = files[index];
                await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO dbo.PlatformContractWitnessFile(WitnessId,Position,Name,Content,StorageVersion)
                    VALUES(@Id,@index,'[encrypted]',@content,1)
                    """, new {row.Id, index, content=ProtectWitnessFile(contact,row.Id,index,file)}, tx, cancellationToken: ct));
            }
        }
        row = await db.QuerySingleAsync<WitnessRow>(new CommandDefinition($"""
            UPDATE dbo.PlatformContractWitness SET State=@state,
            CompletedOnUtc=CASE WHEN @state='Witnessed' THEN clock_timestamp() ELSE NULL END
            WHERE Id=@Id RETURNING {WitnessColumns}
            """, new {row.Id, state}, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return WitnessView(row, actor);
    }

    public async Task<WitnessReceipt> WitnessReceiptAsync(Guid contact, Guid id, string actor, Guid person, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString);
        await db.OpenAsync(ct);
        await RequireAcceptedContactAsync(db, null, contact, actor, person, ct);
        var row = await FindWitnessAsync(db, null, contact, id, ct);
        if (row.State != "Witnessed") throw new ShopRegistrationException("合约尚未完成双方确认。", 409);
        var files = await db.QueryAsync<StoredWitnessFile>(new CommandDefinition(
            "SELECT Position,Name,Content,StorageVersion FROM dbo.PlatformContractWitnessFile WHERE WitnessId=@id ORDER BY Position",
            new {id}, cancellationToken: ct));
        return new(WitnessView(row, actor), ReadWitnessFiles(contact,id,row.Digest,files));
    }
}
