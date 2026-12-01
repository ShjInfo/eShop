using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using eShop.Chat;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    private sealed record ChatRoute(Guid Id,int ShopId,string ShopName,string CustomerSubject,string CustomerName,Guid CustomerPerson,string OwnerSubject,long Revision,DateTime UpdatedOnUtc);
    private const string ChatRouteSql="SELECT c.Id,c.ShopId,s.Name ShopName,c.CustomerSubject,c.CustomerName,c.CustomerPerson,c.OwnerSubject,c.Revision,c.UpdatedOnUtc FROM dbo.PlatformChatConversation c JOIN dbo.Shop s ON s.Id=c.ShopId ";
    private static async Task<ChatRoute> ChatRouteAsync(NpgsqlConnection db,NpgsqlTransaction? tx,Guid id,string actor,bool write,CancellationToken ct)
    {
        var row=await db.QuerySingleOrDefaultAsync<ChatRoute>(new CommandDefinition(ChatRouteSql+"WHERE c.Id=@id AND (c.CustomerSubject=@actor OR c.OwnerSubject=@actor)"+(write?" FOR UPDATE OF c":""),new{id,actor},tx,cancellationToken:ct))
            ??throw new ShopRegistrationException("会话不存在或不属于当前账号。",404);
        if(write)
        {
            var owner=await ResolveMessageCardContactAsync(db,tx!,row.ShopId,null,ct);
            if(owner.Subject!=row.OwnerSubject)throw new ShopRegistrationException("店主已变更，请从店铺重新发起会话；历史会话只读。",409);
            if(!await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.Person WHERE PersonGuid=@CustomerPerson AND Active AND NOT Deleted)",row,tx,cancellationToken:ct)))
                throw new ShopRegistrationException("客户账号当前不能参与会话。",409);
        }
        return row;
    }
    private const string ChatMessageWhere="(m.ThreadId=@id OR m.ThreadId IN(SELECT ThreadId FROM dbo.PlatformChatLegacyThread WHERE ConversationId=@id)) AND ((m.FromSubject=@customer AND m.ToSubject=@owner) OR (m.FromSubject=@owner AND m.ToSubject=@customer))";
    public async Task<Guid> OpenChatAsync(int shop,string actor,Guid person,string name,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var owner=await ResolveMessageCardContactAsync(db,tx,shop,null,ct);
        if(owner.Subject==actor)throw new ShopRegistrationException("这是你经营的店铺，请从实时聊天列表回复客户。",409);
        await LockApplicationAsync(db,tx,$"chat:{shop}:{actor}:{owner.Subject}",ct);
        var id=await db.ExecuteScalarAsync<Guid>(new CommandDefinition("""
            INSERT INTO dbo.PlatformChatConversation(Id,ShopId,CustomerSubject,CustomerName,CustomerPerson,OwnerSubject)
            VALUES(@id,@shop,@actor,@name,@person,@owner) ON CONFLICT(ShopId,CustomerSubject,OwnerSubject)
            DO UPDATE SET CustomerName=excluded.CustomerName RETURNING Id;
            """,new{id=Guid.NewGuid(),shop,actor,name,person,owner=owner.Subject},tx,cancellationToken:ct));
        // Keep original thread URLs and messages intact, while showing previous one-to-one shop letters here.
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PlatformChatLegacyThread(ThreadId,ConversationId)
            SELECT DISTINCT ThreadId,@id FROM dbo.PlatformPrivateMessage WHERE ShopId=@shop AND ApplicationId IS NULL AND ThreadId<>@id
            AND ((FromSubject=@actor AND ToSubject=@owner) OR (FromSubject=@owner AND ToSubject=@actor))
            AND NOT EXISTS(SELECT 1 FROM dbo.PlatformChatConversation WHERE Id=ThreadId)
            ON CONFLICT DO NOTHING;
            """,new{id,shop,actor,owner=owner.Subject},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return id;
    }
    public async Task<ChatConversation[]> ChatsAsync(string actor,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);
        // Historical shop consultations only. One database round trip, including legacy threads.
        return (await db.QueryAsync<ChatConversation>(new CommandDefinition("""
            WITH routes AS (
              SELECT c.*,s.Name ShopName FROM dbo.PlatformChatConversation c JOIN dbo.Shop s ON s.Id=c.ShopId
              WHERE c.CustomerSubject=@actor OR c.OwnerSubject=@actor
              ORDER BY c.UpdatedOnUtc DESC,c.Id LIMIT 100
            )
            SELECT c.Id,c.ShopId,c.ShopName,c.CustomerName,c.CustomerSubject=@actor IsCustomer,c.Revision,
              count(m.Id) FILTER(WHERE m.ToSubject=@actor AND NOT m.IsRead AND NOT m.IsDeletedByRecipient)::int Unread,
              coalesce((array_agg(left(m.Text,100) ORDER BY m.ChatSequence DESC,m.Id DESC)
                FILTER(WHERE (m.FromSubject=@actor AND NOT m.IsDeletedByAuthor)
                  OR (m.ToSubject=@actor AND NOT m.IsDeletedByRecipient)))[1],'开始沟通') Preview,c.UpdatedOnUtc
            FROM routes c LEFT JOIN dbo.PlatformPrivateMessage m
              ON (m.ThreadId=c.Id OR m.ThreadId IN(SELECT ThreadId FROM dbo.PlatformChatLegacyThread WHERE ConversationId=c.Id))
              AND ((m.FromSubject=c.CustomerSubject AND m.ToSubject=c.OwnerSubject)
                OR (m.FromSubject=c.OwnerSubject AND m.ToSubject=c.CustomerSubject))
            GROUP BY c.Id,c.ShopId,c.ShopName,c.CustomerName,c.CustomerSubject,c.Revision,c.UpdatedOnUtc
            ORDER BY c.UpdatedOnUtc DESC,c.Id;
            """,new{actor},cancellationToken:ct))).ToArray();
    }
    private static async Task<ChatConversation> ChatSummaryAsync(NpgsqlConnection db,NpgsqlTransaction? tx,ChatRoute row,string actor,CancellationToken ct)
    {
        var args=new{id=row.Id,actor,customer=row.CustomerSubject,owner=row.OwnerSubject};
        var unread=await db.ExecuteScalarAsync<int>(new CommandDefinition("SELECT count(*)::int FROM dbo.PlatformPrivateMessage m WHERE "+ChatMessageWhere+" AND m.ToSubject=@actor AND NOT m.IsRead AND NOT m.IsDeletedByRecipient",args,tx,cancellationToken:ct));
        var preview=await db.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT left(m.Text,100) FROM dbo.PlatformPrivateMessage m WHERE "+ChatMessageWhere+" AND ((m.FromSubject=@actor AND NOT m.IsDeletedByAuthor) OR(m.ToSubject=@actor AND NOT m.IsDeletedByRecipient)) ORDER BY m.ChatSequence DESC LIMIT 1",args,tx,cancellationToken:ct));
        return new(row.Id,row.ShopId,row.ShopName,row.CustomerName,row.CustomerSubject==actor,row.Revision,unread,preview??"开始沟通",row.UpdatedOnUtc);
    }
    public async Task<ChatSnapshot> ChatAsync(Guid id,string actor,long? before,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);
        var route=await ChatRouteAsync(db,null,id,actor,false,ct);
        var rows=(await db.QueryAsync<ChatMessageRow>(new CommandDefinition("""
            SELECT m.Id,m.ChatSequence Sequence,m.Text,m.ToSubject=@actor IsIncoming,m.IsRead,m.FromName,m.CreatedOnUtc,
                m.ChatProductId ProductId,m.ChatProductName ProductName
            FROM dbo.PlatformPrivateMessage m WHERE
            """+ChatMessageWhere+" AND (CAST(@before AS bigint) IS NULL OR m.ChatSequence<@before) AND ((m.FromSubject=@actor AND NOT m.IsDeletedByAuthor) OR(m.ToSubject=@actor AND NOT m.IsDeletedByRecipient)) ORDER BY m.ChatSequence DESC LIMIT 101",new{id,actor,before,customer=route.CustomerSubject,owner=route.OwnerSubject},cancellationToken:ct))).ToArray();
        var messages=rows.Take(100).Reverse().Select(m=>new ChatMessage(m.Id,m.Sequence,m.Text,m.IsIncoming,m.IsRead,m.FromName,m.CreatedOnUtc,[],m.ProductId,m.ProductName)).ToArray();
        var files=(await db.QueryAsync<ChatFileRow>(new CommandDefinition("SELECT MessageId,Id,FileName,octet_length(Content)::bigint Size FROM dbo.PlatformMessageAttachment WHERE MessageId=ANY(@ids) ORDER BY FileName,Id",new{ids=messages.Select(m=>m.Id).ToArray()},cancellationToken:ct))).ToLookup(f=>f.MessageId);
        for(var i=0;i<messages.Length;i++)messages[i]=messages[i] with{Attachments=files[messages[i].Id].Select(f=>new ChatAttachment(f.Id,f.FileName,f.Size)).ToArray()};
        return new(await ChatSummaryAsync(db,null,route,actor,ct),messages,await ChatAddressesAsync(db,id,ct),rows.Length>100);
    }
    public async Task SendChatAsync(Guid id,ChatSend input,string actor,string name,CancellationToken ct)
    {
        var text=input.Text?.Trim()??"";var files=input.Files??[];
        if(input.Id==Guid.Empty||text.Length>4000||files.Length>6||files.Any(f=>f is null)||text.Length==0&&files.Length==0)throw new ShopRegistrationException("请输入消息或选择附件，文字最多4000字、附件最多6个。",400);
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await LockApplicationAsync(db,tx,"message:"+input.Id,ct);
        var route=await ChatRouteAsync(db,tx,id,actor,true,ct);
        var limit=await db.ExecuteScalarAsync<long>(new CommandDefinition("SELECT MaxAttachmentBytes FROM dbo.PlatformMessageSettings WHERE Id=1",transaction:tx,cancellationToken:ct));
        ValidateMessageFiles(files.Select(f=>new MessageAttachmentFile(f.FileName,f.Content)).ToArray(),Math.Min(limit,20*1024*1024));
        var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{id,text,files,input.ProductId}));
        var old=await db.QuerySingleOrDefaultAsync<SendBatch>(new CommandDefinition("SELECT FromSubject,RequestHash FROM dbo.PlatformMessageSendBatch WHERE Id=@Id",new{input.Id},tx,cancellationToken:ct));
        if(old is not null)
        {
            if(old.FromSubject!=actor||!old.RequestHash.SequenceEqual(hash))throw new ShopRegistrationException("这条发送请求已用于其他内容，请重新核对。",409);
            await tx.CommitAsync(ct);return;
        }
        var recipient=actor==route.CustomerSubject?route.OwnerSubject:route.CustomerSubject;
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.PlatformMessageSendBatch(Id,FromSubject,RequestHash) VALUES(@Id,@actor,@hash)",new{input.Id,actor,hash},tx,cancellationToken:ct));
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PlatformPrivateMessage(Id,ThreadId,ShopId,FromSubject,FromName,ToSubject,Subject,Text,ChatProductId)
            VALUES(@messageId,@conversationId,@shop,@actor,@name,@recipient,@title,@text,@ProductId)
            """,new{messageId=input.Id,conversationId=id,shop=route.ShopId,actor,name,recipient,title=route.ShopName+" · 在线沟通",text,ProductId=input.ProductId is >0?input.ProductId:null},tx,cancellationToken:ct));
        foreach(var file in files)await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.PlatformMessageAttachment(Id,MessageId,FileName,Content) VALUES(@fileId,@messageId,@FileName,@Content)",new{fileId=Guid.NewGuid(),messageId=input.Id,file.FileName,file.Content},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
    }
    public async Task ReadChatAsync(Guid id,long through,string actor,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);var route=await ChatRouteAsync(db,null,id,actor,false,ct);
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformPrivateMessage m SET IsRead=true WHERE "+ChatMessageWhere+" AND m.ToSubject=@actor AND NOT m.IsRead AND m.ChatSequence<=@through",new{id,actor,through,customer=route.CustomerSubject,owner=route.OwnerSubject},cancellationToken:ct));
    }
    private sealed record ChatAddressRow(Guid Id,Guid ConversationId,Guid MessageId,Guid? AttachmentId,string FieldsJson,long Revision,string State,string Warning,Guid? OrderId);
    private sealed record ChatMessageRow(Guid Id,long Sequence,string Text,bool IsIncoming,bool IsRead,string FromName,DateTime CreatedOnUtc,int? ProductId,string? ProductName);
    private sealed record ChatFileRow(Guid MessageId,Guid Id,string FileName,long Size);
    private const string ChatAddressSelect="SELECT Id,ConversationId,MessageId,AttachmentId,FieldsJson,Revision,State,Warning,OrderId FROM dbo.PlatformChatAddress ";
    private static ChatAddressCandidate AddressDto(ChatAddressRow row)=>new(row.Id,row.ConversationId,row.MessageId,row.AttachmentId,JsonSerializer.Deserialize<ChatAddressFields>(row.FieldsJson)!,row.Revision,row.State,row.Warning,row.OrderId);
    private static async Task<ChatAddressCandidate[]> ChatAddressesAsync(NpgsqlConnection db,Guid id,CancellationToken ct)
        =>(await db.QueryAsync<ChatAddressRow>(new CommandDefinition(ChatAddressSelect+"WHERE ConversationId=@id ORDER BY CreatedOnUtc DESC LIMIT 50",new{id},cancellationToken:ct))).Select(AddressDto).ToArray();
    public async Task<ChatAddressCandidate> RecognizeChatAddressAsync(Guid id,ChatRecognize input,string actor,ChatImageReader images,CancellationToken ct)
    {
        if(!input.Confirmed)throw new ShopRegistrationException("请确认仅识别所选消息或图片中的收货信息。",400);
        // A source may be older than the current page. Read it with the same participant constraints.
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);var route=await ChatRouteAsync(db,null,id,actor,false,ct);
        var source=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT m.Text FROM dbo.PlatformPrivateMessage m WHERE "+ChatMessageWhere+" AND m.Id=@message AND ((m.FromSubject=@actor AND NOT m.IsDeletedByAuthor) OR(m.ToSubject=@actor AND NOT m.IsDeletedByRecipient))",new{id,actor,message=input.MessageId,customer=route.CustomerSubject,owner=route.OwnerSubject},cancellationToken:ct))??throw new ShopRegistrationException("原消息不存在或无权识别。",404);
        var old=(await ChatAddressesAsync(db,id,ct)).FirstOrDefault(c=>c.MessageId==input.MessageId&&c.AttachmentId==input.AttachmentId);
        if(old is not null)return old;
        if(input.AttachmentId is {} fileId)
        {
            var file=await db.QuerySingleOrDefaultAsync<MessageAttachmentFile>(new CommandDefinition("SELECT FileName,Content FROM dbo.PlatformMessageAttachment WHERE Id=@fileId AND MessageId=@message",new{fileId,message=input.MessageId},cancellationToken:ct))??throw new ShopRegistrationException("图片不属于所选消息。",404);
            source=await images.ReadAsync(file,ct);
        }
        var extracted=ChatAddressRules.Extract(source);var key=Guid.NewGuid();
        await using var tx=await db.BeginTransactionAsync(ct);
        route=await ChatRouteAsync(db,tx,id,actor,true,ct);
        await LockApplicationAsync(db,tx,$"chat-source:{id}:{input.MessageId}:{input.AttachmentId}",ct);
        var existing=await db.QuerySingleOrDefaultAsync<ChatAddressRow>(new CommandDefinition(ChatAddressSelect+"WHERE ConversationId=@id AND MessageId=@MessageId AND AttachmentId IS NOT DISTINCT FROM CAST(@AttachmentId AS uuid)",new{id,input.MessageId,input.AttachmentId},tx,cancellationToken:ct));
        if(existing is not null){await tx.CommitAsync(ct);return AddressDto(existing);}
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.PlatformChatAddress(Id,ConversationId,MessageId,AttachmentId,FieldsJson,Warning,CreatedBy) VALUES(@key,@id,@MessageId,@AttachmentId,@json,@warning,@actor)",new{key,id,input.MessageId,input.AttachmentId,json=JsonSerializer.Serialize(extracted.Fields),warning=extracted.Warning,actor},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        await NotifyChatAsync(db,route,ct);
        return new(key,id,input.MessageId,input.AttachmentId,extracted.Fields,1,"Proposed",extracted.Warning);
    }
    private static Task NotifyChatAsync(NpgsqlConnection db,ChatRoute route,CancellationToken ct)=>db.ExecuteAsync(new CommandDefinition("SELECT pg_notify('platform_chat_changed',@payload)",new{payload=JsonSerializer.Serialize(new{from=route.CustomerSubject,to=route.OwnerSubject})},cancellationToken:ct));
    public async Task<ChatAddressCandidate> EditChatAddressAsync(Guid id,Guid candidate,ChatAddressEdit input,string actor,CancellationToken ct)
    {
        var fields=ChatAddressRules.Validate(input.Fields);await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var route=await ChatRouteAsync(db,tx,id,actor,true,ct);
        var changed=await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformChatAddress SET FieldsJson=@json,Revision=Revision+1 WHERE Id=@candidate AND ConversationId=@id AND Revision=@Revision AND State='Proposed'",new{id,candidate,input.Revision,json=JsonSerializer.Serialize(fields)},tx,cancellationToken:ct));
        if(changed!=1)throw new ShopRegistrationException("地址候选已被修改或已使用，请刷新后核对。",409);
        await tx.CommitAsync(ct);await NotifyChatAsync(db,route,ct);return(await ChatAddressesAsync(db,id,ct)).Single(c=>c.Id==candidate);
    }
    public async Task<ChatOrder[]> ChatOrdersAsync(Guid id,string actor,HostedShopRuntime runtime,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);var route=await ChatRouteAsync(db,null,id,actor,false,ct);
        if(actor!=route.CustomerSubject)throw new ShopRegistrationException("由客户本人选择订单并确认收货地址。",403);
        var connection=await runtime.HistoryConnectionAsync(route.ShopId,ct);
        return await new HostedShopCommerce(connection).ChatAddressOrdersAsync(actor,ct);
    }
    public async Task<ChatAddressApplied> ApplyChatAddressAsync(Guid id,Guid candidate,ChatAddressApply input,string actor,HostedShopRuntime runtime,CancellationToken ct)
    {
        if(!input.Confirmed)throw new ShopRegistrationException("请明确确认收货信息及本次订单。",400);
        var fields=ChatAddressRules.Validate(input.Fields);
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        var route=await ChatRouteAsync(db,tx,id,actor,true,ct);
        if(actor!=route.CustomerSubject)throw new ShopRegistrationException("请由客户本人确认并应用收货地址。",403);
        var row=await db.QuerySingleOrDefaultAsync<ChatAddressRow>(new CommandDefinition(ChatAddressSelect+"WHERE Id=@candidate AND ConversationId=@id FOR UPDATE",new{candidate,id},tx,cancellationToken:ct))??throw new ShopRegistrationException("地址候选不存在。",404);
        if(row.State!="Applied"&&row.Revision!=input.Revision)throw new ShopRegistrationException("候选已更新，请重新核对。",409);
        if(row.State=="Applied"&&(row.OrderId!=input.OrderId||JsonSerializer.Serialize(fields)!=row.FieldsJson))throw new ShopRegistrationException("该候选已用于另一内容或订单，请重新识别。",409);
        // Recheck active shop/owner above. Shop database owns the atomic order update, revision and replay receipt.
        var connection=await runtime.HistoryConnectionAsync(route.ShopId,ct);
        var result=await new HostedShopCommerce(connection).ApplyChatAddressAsync(actor,candidate,id,input.OrderId,input.OrderRevision,fields,ct);
        await db.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformChatAddress SET FieldsJson=@json,State='Applied',OrderId=@OrderId,Revision=Revision+1 WHERE Id=@candidate AND State='Proposed'",new{candidate,input.OrderId,json=JsonSerializer.Serialize(fields)},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);await NotifyChatAsync(db,route,ct);return result;
    }
}
