using System.Text.Json;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

internal sealed record PrivateDeliveryPreference(bool AllowSend = false, bool AllowReceive = false, long Revision = 0);
internal sealed record PrivateDeliveryPolicy(PrivateDeliveryPreference Own, bool PeerAllowsReceive, int Protocol = 1, int RetentionDays = 7);
internal sealed record PrivateMailboxRow(Guid Id, Guid ContactId, string Sender, bool Incoming, string SenderDevice,
    string RecipientDevice, int PacketCount, string State, DateTime CreatedOnUtc, DateTime ExpiresOnUtc, DateTime? DeliveredOnUtc, string? AckContent);

public sealed partial class PlatformAdminRepository
{
    private static long MailboxInteger(JsonElement input,string name)
    {
        var value=OlmJson.Get(input,name);
        if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt64(out var number))throw OlmJson.Invalid();
        return number;
    }

    internal async Task<PrivateDeliveryPolicy> PrivateDeliveryPolicyAsync(Guid contact, string actor, Guid person, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString); await db.OpenAsync(ct);
        var row = await RequireAcceptedContactAsync(db, null, contact, actor, person, ct);
        async Task<PrivateDeliveryPreference> Read(string subject) => await db.QuerySingleOrDefaultAsync<PrivateDeliveryPreference>(
            new CommandDefinition("SELECT AllowSend,AllowReceive,Revision FROM dbo.PlatformPrivateDeliveryPreference WHERE Subject=@subject",new {subject},cancellationToken:ct)) ?? new();
        var own = await Read(actor); var peer = await Read(row.Sender == actor ? row.Recipient : row.Sender);
        return new(own, peer.AllowReceive);
    }

    internal async Task<PrivateDeliveryPolicy> SavePrivateDeliveryAsync(Guid contact, string actor, Guid person, JsonElement input, CancellationToken ct)
    {
        var send = OlmJson.Get(input,"allowSend"); var receive = OlmJson.Get(input,"allowReceive");
        if (send.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || receive.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            MailboxInteger(input,"consentVersion") != 1)
            throw OlmJson.Invalid();
        var revision=MailboxInteger(input,"revision");
        await using var db = new NpgsqlConnection(_connectionString); await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await RequireAcceptedContactAsync(db,tx,contact,actor,person,ct);
        await LockApplicationAsync(db,tx,"private-delivery:"+actor,ct);
        var before = await db.QuerySingleOrDefaultAsync<PrivateDeliveryPreference>(new CommandDefinition(
            "SELECT AllowSend,AllowReceive,Revision FROM dbo.PlatformPrivateDeliveryPreference WHERE Subject=@actor",new {actor},tx,cancellationToken:ct)) ?? new();
        if (before.Revision != revision) throw new ShopRegistrationException("投递设置已在另一端修改，请刷新后重试。",409);
        var allowSend=send.GetBoolean(); var allowReceive=receive.GetBoolean();
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PlatformPrivateDeliveryPreference(Subject,AllowSend,AllowReceive,Revision) VALUES(@actor,@allowSend,@allowReceive,1)
            ON CONFLICT(Subject) DO UPDATE SET AllowSend=@allowSend,AllowReceive=@allowReceive,Revision=dbo.PlatformPrivateDeliveryPreference.Revision+1,UpdatedOnUtc=clock_timestamp();
            INSERT INTO dbo.PlatformPrivateDeliveryPreferenceAudit(Subject,Revision,AllowSend,AllowReceive)
            SELECT Subject,Revision,AllowSend,AllowReceive FROM dbo.PlatformPrivateDeliveryPreference WHERE Subject=@actor;
            """,new {actor,allowSend,allowReceive},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return await PrivateDeliveryPolicyAsync(contact,actor,person,ct);
    }

    private static void RequireMailboxDevices(OlmContact contact, string device, string? peer)
    {
        if (contact.Own?.DeviceId != device || contact.Peer?.DeviceId != peer) throw OlmJson.DifferentDevice();
        if (!contact.Own.Verified || contact.Peer?.Verified != true) throw OlmJson.Unverified();
    }

    internal async Task<object> PrivateMailboxActionAsync(Guid id, string action, string actor, Guid person,
        string device, string? peer, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(_connectionString); await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var relation = await RequireAcceptedContactAsync(db,tx,id,actor,person,ct);
        await LockApplicationAsync(db,tx,"private-olm:"+id,ct);
        var devices = await ReadOlmDevicesAsync(db,tx,id,ct);
        var incoming=relation.Recipient==actor;
        var contact = new OlmContact(id,incoming,devices.SingleOrDefault(x=>x.Incoming==incoming)?.ToDevice(),devices.SingleOrDefault(x=>x.Incoming!=incoming)?.ToDevice());
        RequireMailboxDevices(contact,device,peer);
        // Expired contents are never returned, including immediately after restoring a database backup.
        if (action == "mail-list")
        {
            var rows = (await db.QueryAsync<PrivateMailboxRow>(new CommandDefinition("""
                SELECT Id,ContactId,Sender,Incoming,SenderDevice,RecipientDevice,PacketCount,State,CreatedOnUtc,ExpiresOnUtc,DeliveredOnUtc,AckContent::text
                FROM dbo.PlatformPrivateMailbox WHERE ContactId=@id AND Incoming<>@incoming AND State='Queued'
                    AND SenderDevice=@peer AND RecipientDevice=@device AND ExpiresOnUtc>clock_timestamp()
                ORDER BY CreatedOnUtc,Id LIMIT 20
                """,new {id,incoming,peer,device},tx,cancellationToken:ct))).ToArray();
            await tx.CommitAsync(ct); return rows.Select(x=>new {x.Id,x.PacketCount,x.ExpiresOnUtc}).ToArray();
        }
        if (!Guid.TryParse(OlmJson.String(input,"mailId"),out var mailId) || mailId==Guid.Empty) throw OlmJson.Invalid();
        var row=await db.QuerySingleOrDefaultAsync<PrivateMailboxRow>(new CommandDefinition(
            "SELECT Id,ContactId,Sender,Incoming,SenderDevice,RecipientDevice,PacketCount,State,CreatedOnUtc,ExpiresOnUtc,DeliveredOnUtc,AckContent::text FROM dbo.PlatformPrivateMailbox WHERE Id=@mailId AND ContactId=@id FOR UPDATE",new {mailId,id},tx,cancellationToken:ct));
        if(row is not null && row.ExpiresOnUtc<=DateTime.UtcNow && row.State is "Uploading" or "Queued")
        {
            await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformPrivateMailbox SET State='Expired' WHERE Id=@mailId; DELETE FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@mailId",new {mailId},tx,cancellationToken:ct));
            row=row with{State="Expired"};
        }
        if (action == "mail-begin" && row is null)
        {
            var packetCount=MailboxInteger(input,"packetCount");
            if (packetCount is <1 or >1100) throw OlmJson.Invalid();
            var recipient=relation.Sender==actor?relation.Recipient:relation.Sender;
            // A common account lock also serializes concurrent settings changes and quota checks across contacts.
            foreach(var subject in new[]{actor,recipient}.Order(StringComparer.Ordinal))
                await LockApplicationAsync(db,tx,"private-delivery:"+subject,ct);
            var allowed=await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS(SELECT 1 FROM dbo.PlatformPrivateDeliveryPreference WHERE Subject=@actor AND AllowSend)
                   AND EXISTS(SELECT 1 FROM dbo.PlatformPrivateDeliveryPreference WHERE Subject=@recipient AND AllowReceive)
                """,new {actor,recipient},tx,cancellationToken:ct));
            if(!allowed)throw new ShopRegistrationException("双方未允许离线托管，消息继续保存在本机。",412);
            var used=await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT COALESCE(sum(PacketCount),0)::int FROM dbo.PlatformPrivateMailbox
                WHERE Sender=@actor AND State IN ('Uploading','Queued') AND ExpiresOnUtc>clock_timestamp()
                """,new {actor},tx,cancellationToken:ct));
            var count=await db.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT count(*)::int FROM dbo.PlatformPrivateMailbox WHERE Sender=@actor AND CreatedOnUtc>clock_timestamp()-interval '1 day'
                """,new {actor},tx,cancellationToken:ct));
            if(used+packetCount>4000||count>=100)throw new ShopRegistrationException("离线信箱额度已满，消息保留本机，请稍后重试。",429);
            row=await db.QuerySingleOrDefaultAsync<PrivateMailboxRow>(new CommandDefinition("""
                INSERT INTO dbo.PlatformPrivateMailbox(Id,ContactId,Sender,Incoming,SenderDevice,RecipientDevice,PacketCount)
                VALUES(@mailId,@id,@actor,@incoming,@device,@peer,@packetCount)
                ON CONFLICT(Id) DO NOTHING
                RETURNING Id,ContactId,Sender,Incoming,SenderDevice,RecipientDevice,PacketCount,State,CreatedOnUtc,ExpiresOnUtc,DeliveredOnUtc,AckContent::text
                """,new {mailId,id,actor,incoming,device,peer,packetCount},tx,cancellationToken:ct));
            if(row is null)throw new ShopRegistrationException("离线投递编号已使用，请重新创建投递。",409);
        }
        if(row is null)throw new ShopRegistrationException("未找到离线投递。",404);
        var own=row.Sender==actor;
        if(row.SenderDevice!=(own?device:peer)||row.RecipientDevice!=(own?peer:device))throw OlmJson.DifferentDevice();
        object Result()=>new {row.Id,state=row.State=="Delivered"&&row.ExpiresOnUtc<=DateTime.UtcNow?"Expired":row.State,row.ExpiresOnUtc,row.DeliveredOnUtc,
            receipt=own&&row.AckContent is not null&&row.ExpiresOnUtc>DateTime.UtcNow?new PrivateOlmEvent("m.room.encrypted",contact.PeerUser,OlmJson.Parse(row.AckContent)):null};
        if(action is "mail-begin" or "mail-status")
        {
            if(!own)throw new ShopRegistrationException("只能查看本人的投递状态。",403);
            if(action=="mail-begin" && MailboxInteger(input,"packetCount")!=row.PacketCount)throw OlmJson.Invalid();
        }
        else if(action=="mail-put")
        {
            if(!own)throw new ShopRegistrationException("只能上传本人密文。",403);
            if(row.State!="Uploading") { await tx.CommitAsync(ct); return Result(); }
            var packets=OlmJson.Get(input,"packets");
            if(packets.ValueKind!=JsonValueKind.Array||packets.GetArrayLength() is <1 or >2)throw OlmJson.Invalid();
            foreach(var packet in packets.EnumerateArray())
            {
                var position=MailboxInteger(packet,"position");
                if(position<0||position>=row.PacketCount)throw OlmJson.Invalid();
                var content=OlmJson.Get(packet,"content");
                if(content.ValueKind!=JsonValueKind.Object)throw OlmJson.Invalid();
                PrivateOlmRelay.CheckEncrypted(content,contact.Own!.DeviceKeys,contact.Peer!.DeviceKeys,device,peer!);
                var json=content.GetRawText();
                var existing=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
                    "SELECT Content::text FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@mailId AND Position=@position",new {mailId,position},tx,cancellationToken:ct));
                if(existing is not null && !JsonElement.DeepEquals(OlmJson.Parse(existing),content))throw new ShopRegistrationException("投递重试必须使用原密文。",409);
                if(existing is null)await db.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO dbo.PlatformPrivateMailboxPacket(MailboxId,Position,Content) VALUES(@mailId,@position,CAST(@json AS jsonb))
                    """,new {mailId,position,json},tx,cancellationToken:ct));
            }
        }
        else if(action=="mail-commit")
        {
            if(!own)throw new ShopRegistrationException("只能提交本人投递。",403);
            if(row.State=="Uploading")
            {
                var received=await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT count(*)::int FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@mailId",new {mailId},tx,cancellationToken:ct));
                if(received!=row.PacketCount)throw new ShopRegistrationException("加密内容尚未完整上传。",409);
                await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformPrivateMailbox SET State='Queued' WHERE Id=@mailId",new {mailId},tx,cancellationToken:ct));
                row=row with{State="Queued"};
            }
        }
        else if(action=="mail-fetch")
        {
            if(own)throw new ShopRegistrationException("只能领取发给本人的密文。",403);
            if(row.State!="Queued")throw new ShopRegistrationException("该投递已领取或过期。",410);
            var position=MailboxInteger(input,"position");
            if(position<0||position>=row.PacketCount)throw OlmJson.Invalid();
            var packets=(await db.QueryAsync<MailboxPacket>(new CommandDefinition("""
                SELECT Position,Content::text FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@mailId AND Position>=@position ORDER BY Position LIMIT 8
                """,new {mailId,position},tx,cancellationToken:ct))).ToArray();
            await tx.CommitAsync(ct);
            return new {sender=contact.PeerUser,packets=packets.Select(p=>new {p.Position,content=OlmJson.Parse(p.Content)})};
        }
        else if(action=="mail-ack")
        {
            if(own)throw new ShopRegistrationException("只有接收设备可以确认送达。",403);
            var ack=OlmJson.Get(input,"content");if(ack.ValueKind!=JsonValueKind.Object)throw OlmJson.Invalid();
            PrivateOlmRelay.CheckEncrypted(ack,contact.Own!.DeviceKeys,contact.Peer!.DeviceKeys,device,peer!);
            if(row.State=="Queued")
            {
                var ackJson=ack.GetRawText();
                var delivered=await db.ExecuteScalarAsync<DateTime>(new CommandDefinition("""
                    UPDATE dbo.PlatformPrivateMailbox SET State='Delivered',DeliveredOnUtc=clock_timestamp(),AckContent=CAST(@ackJson AS jsonb) WHERE Id=@mailId RETURNING DeliveredOnUtc
                    """,new {mailId,ackJson},tx,cancellationToken:ct));
                await db.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.PlatformPrivateMailboxPacket WHERE MailboxId=@mailId",new {mailId},tx,cancellationToken:ct));
                row=row with{State="Delivered",DeliveredOnUtc=delivered,AckContent=ackJson};
            }
        }
        else throw OlmJson.Invalid();
        await tx.CommitAsync(ct);return Result();
    }
    private sealed record MailboxPacket(int Position,string Content);
    internal static Task CleanupPrivateMailboxAsync(NpgsqlConnection db,NpgsqlTransaction? tx,CancellationToken ct)=>db.ExecuteAsync(new CommandDefinition("""
        UPDATE dbo.PlatformPrivateMailbox SET State='Expired' WHERE State IN ('Uploading','Queued') AND ExpiresOnUtc<=clock_timestamp();
        DELETE FROM dbo.PlatformPrivateMailboxPacket p USING dbo.PlatformPrivateMailbox m WHERE p.MailboxId=m.Id AND m.State IN ('Delivered','Expired');
        UPDATE dbo.PlatformPrivateMailbox SET AckContent=NULL WHERE ExpiresOnUtc<=clock_timestamp() AND AckContent IS NOT NULL;
        DELETE FROM dbo.PlatformPrivateMailbox WHERE ExpiresOnUtc<clock_timestamp()-interval '7 days';
        """,transaction:tx,cancellationToken:ct));
}

internal sealed class PrivateMailboxCleanup(IConfiguration configuration,ILogger<PrivateMailboxCleanup> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await using var db=new NpgsqlConnection(configuration.GetConnectionString("platformdb"));await db.OpenAsync(stoppingToken);await PlatformAdminRepository.CleanupPrivateMailboxAsync(db,null,stoppingToken); }
            catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception error){logger.LogWarning("Private mailbox cleanup unavailable ({Type}).",error.GetType().Name);}
        }while(await timer.WaitForNextTickAsync(stoppingToken));
    }
}
