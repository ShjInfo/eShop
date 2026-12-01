using System.Security.Claims;
using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record PlatformMessage(Guid Id,Guid ThreadId,Guid? ReplyToMessageId,string Subject,string Text,string FromName,bool IsRead,bool IsIncoming,DateTime CreatedOnUtc,Guid? ApplicationId=null,bool IsGroupBuying=false,bool IsSystem=false,Guid? ContactId=null)
{
    public IReadOnlyList<MessageAttachmentInfo> Attachments {get;set;}=[];
}
public sealed record UnreadMessageCount(int Count);
public sealed record ClearMessageInbox(Guid[]? Ids,bool ReadOnly=false);
public sealed record ReplyPlatformMessage(Guid Id,string Text);
public sealed record SendPlatformMessage(Guid Id,string RecipientUserName,string Subject,string Text,MessageAttachmentFile[]? Attachments=null,Guid? ApplicationId=null,int? ShopId=null,string? ExpectedSenderSubject=null,Guid? DistrictId=null,Guid? ExpectedRecipientPerson=null,Guid? ContactId=null);

public sealed partial class PlatformAdminRepository
{
    private const string RecipientSql="(ToSubject=@subject OR (ToSubject IS NULL AND ToPersonGuid=@person))";
    private const string SenderSql="(FromSubject=@subject OR (FromSubject IS NULL AND FromPersonGuid=@person))";
    private const string MessageSelect = """
        SELECT Id,ThreadId,ReplyToMessageId,Subject,Text,FromName,IsRead,
            CASE WHEN
        """ + RecipientSql + """
             THEN true ELSE false END AS IsIncoming,CreatedOnUtc,ApplicationId,
            coalesce(FromSubject='group-buying',false) AS IsGroupBuying,
            (StatusRevision IS NOT NULL OR coalesce(FromSubject IN ('platform','group-buying'),false)) AS IsSystem,
            (SELECT c.Id FROM dbo.PlatformContactRequest c
             WHERE c.State='Accepted' AND StatusRevision IS NULL
               AND coalesce(FromSubject NOT IN ('platform','group-buying'),true)
               AND ((c.Sender=@subject AND c.SenderPerson=@person
                     AND (c.Recipient=CASE WHEN ToSubject=@subject OR (ToSubject IS NULL AND ToPersonGuid=@person) THEN FromSubject ELSE ToSubject END
                       OR (CASE WHEN ToSubject=@subject OR (ToSubject IS NULL AND ToPersonGuid=@person) THEN FromSubject ELSE ToSubject END IS NULL
                         AND c.RecipientPerson=CASE WHEN ToSubject=@subject OR (ToSubject IS NULL AND ToPersonGuid=@person) THEN FromPersonGuid ELSE ToPersonGuid END)))
                 OR (c.Recipient=@subject AND c.RecipientPerson=@person
                     AND (c.Sender=CASE WHEN ToSubject=@subject OR (ToSubject IS NULL AND ToPersonGuid=@person) THEN FromSubject ELSE ToSubject END
                       OR (CASE WHEN ToSubject=@subject OR (ToSubject IS NULL AND ToPersonGuid=@person) THEN FromSubject ELSE ToSubject END IS NULL
                         AND c.SenderPerson=CASE WHEN ToSubject=@subject OR (ToSubject IS NULL AND ToPersonGuid=@person) THEN FromPersonGuid ELSE ToPersonGuid END))))
             ORDER BY c.Id LIMIT 1) AS ContactId
        FROM dbo.PlatformPrivateMessage
        """ + " ";

    public async Task<IReadOnlyList<PlatformMessage>> GetContactLettersAsync(Guid id, string subject, Guid person, CancellationToken ct)
    {
        // Use the same accepted-contact and person checks as encrypted conversations.
        await OlmStateAsync(id, subject, person, ct);
        await using var db = new NpgsqlConnection(_connectionString);
        var visibility = "((" + RecipientSql + " AND NOT IsDeletedByRecipient) OR (" + SenderSql + " AND NOT IsDeletedByAuthor))";
        var rows = (await db.QueryAsync<PlatformMessage>(new CommandDefinition(
            "SELECT * FROM (" + MessageSelect + "WHERE " + visibility + ") letters WHERE ContactId=@id ORDER BY CreatedOnUtc,Id;",
            new { id, subject, person }, cancellationToken: ct))).AsList();
        foreach (var row in rows)
            row.Attachments = (await db.QueryAsync<MessageAttachmentInfo>(new CommandDefinition(
                "SELECT Id,FileName,CAST(octet_length(Content) AS bigint) Size FROM dbo.PlatformMessageAttachment WHERE MessageId=@id ORDER BY FileName,Id;",
                new { id = row.Id }, cancellationToken: ct))).AsList();
        return rows;
    }
    public async Task<IReadOnlyList<PlatformMessage>> GetApplicationMessagesAsync(Guid applicationId,string subject,Guid? person,CancellationToken ct)
    {
        await using var connection=new NpgsqlConnection(_connectionString);
        return (await connection.QueryAsync<PlatformMessage>(new CommandDefinition(MessageSelect+"WHERE ApplicationId=@applicationId AND (("+RecipientSql+" AND IsDeletedByRecipient=false) OR ("+SenderSql+" AND IsDeletedByAuthor=false)) ORDER BY CreatedOnUtc DESC,Id;",new{applicationId,subject,person},cancellationToken:ct))).AsList();
    }
    public async Task<UnreadMessageCount> GetUnreadMessagesAsync(string subject,Guid? person,CancellationToken ct)
    {
        await using var connection=new NpgsqlConnection(_connectionString);
        return new(await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT CAST(COUNT(*) AS integer) FROM dbo.PlatformPrivateMessage WHERE "+RecipientSql+" AND IsRead=false AND IsDeletedByRecipient=false;",new{subject,person},cancellationToken:ct)));
    }
    public async Task<IReadOnlyList<PlatformMessage>> GetMessagesAsync(string subject,Guid? person,CancellationToken ct)
    {
        await using var connection=new NpgsqlConnection(_connectionString);
        return (await connection.QueryAsync<PlatformMessage>(new CommandDefinition(MessageSelect+"WHERE "+RecipientSql+" AND IsDeletedByRecipient=false ORDER BY IsRead,CreatedOnUtc DESC,Id LIMIT 100;",new{subject,person},cancellationToken:ct))).AsList();
    }
    public async Task<IReadOnlyList<PlatformMessage>> GetMessageThreadAsync(Guid threadId,string subject,Guid? person,CancellationToken ct)
    {
        await using var connection=new NpgsqlConnection(_connectionString);
        var visibility="(("+RecipientSql+" AND IsDeletedByRecipient=false) OR ("+SenderSql+" AND IsDeletedByAuthor=false))";
        var rows=(await connection.QueryAsync<PlatformMessage>(new CommandDefinition(MessageSelect+"WHERE ThreadId=@threadId AND "+visibility+" ORDER BY CreatedOnUtc,Id;",new{threadId,subject,person},cancellationToken:ct))).AsList();
        if(rows.Count==0)throw new ShopRegistrationException("消息不存在或无权查看。",404);
        var attachments=(await connection.QueryAsync<ThreadAttachment>(new CommandDefinition(
            "SELECT MessageId,Id,FileName,octet_length(Content)::bigint Size FROM dbo.PlatformMessageAttachment WHERE MessageId=ANY(@ids) ORDER BY FileName,Id;",
            new{ids=rows.Select(row=>row.Id).ToArray()},cancellationToken:ct))).ToLookup(file=>file.MessageId);
        foreach(var row in rows)row.Attachments=attachments[row.Id].Select(file=>new MessageAttachmentInfo(file.Id,file.FileName,file.Size)).ToArray();
        return rows;
    }
    private sealed record ThreadAttachment(Guid MessageId,Guid Id,string FileName,long Size);
    public async Task<UnreadMessageCount> ReadMessageThreadAsync(Guid threadId,string subject,Guid? person,CancellationToken ct)
    {
        await GetMessageThreadAsync(threadId,subject,person,ct);
        await using var connection=new NpgsqlConnection(_connectionString);
        await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformPrivateMessage SET IsRead=true WHERE ThreadId=@threadId AND "+RecipientSql+" AND IsDeletedByRecipient=false;",new{threadId,subject,person},cancellationToken:ct));
        return await GetUnreadMessagesAsync(subject,person,ct);
    }
    public async Task ReplyMessageAsync(Guid parentId,ReplyPlatformMessage request,string subject,Guid? person,string fromName,CancellationToken ct)
    {
        var body=request.Text?.Trim()??"";
        if(request.Id==Guid.Empty||body.Length is 0 or >4000)throw new ShopRegistrationException("回复内容须为 1 至 4000 字。",400);
        await using var connection=new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction=(NpgsqlTransaction)await connection.BeginTransactionAsync(ct);
        await LockApplicationAsync(connection,transaction,"message:"+request.Id,ct);
        var parent=await connection.QuerySingleOrDefaultAsync<MessageRoute>(new CommandDefinition(
            "SELECT ThreadId,ShopId,FromSubject,FromPersonGuid,Subject,ApplicationId FROM dbo.PlatformPrivateMessage WHERE Id=@parentId AND "+RecipientSql+" AND IsDeletedByRecipient=false;",new{parentId,subject,person},transaction,cancellationToken:ct))
            ??throw new ShopRegistrationException("消息不存在或不能回复。",404);
        var existing=await connection.QuerySingleOrDefaultAsync<ReplyIdentity>(new CommandDefinition("SELECT ReplyToMessageId,FromSubject,Text FROM dbo.PlatformPrivateMessage WHERE Id=@id;",new{id=request.Id},transaction,cancellationToken:ct));
        if(existing is not null)
        {
            if(existing.FromSubject!=subject||existing.ReplyToMessageId!=parentId||existing.Text!=body)throw new ShopRegistrationException("该回复已提交，请刷新会话后再操作。",409);
            await transaction.CommitAsync(ct);return;
        }
        if(parent.FromSubject=="group-buying")throw new ShopRegistrationException("集采通知无需回复。",409);
        if(parent.FromSubject is null&&parent.FromPersonGuid is null)throw new ShopRegistrationException("原发送人身份缺失，暂不能回复。",409);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.PlatformPrivateMessage(Id,ThreadId,ReplyToMessageId,ShopId,FromSubject,FromPersonGuid,FromName,ToSubject,ToPersonGuid,Subject,Text,ApplicationId)
            VALUES(@id,@ThreadId,@parentId,@ShopId,@subject,@person,@fromName,@toSubject,@toPerson,@title,@body,@ApplicationId);
            """,new{id=request.Id,parent.ThreadId,parentId,parent.ShopId,parent.ApplicationId,subject,person,fromName,toSubject=parent.FromSubject,toPerson=parent.FromSubject is null?parent.FromPersonGuid:null,title=parent.Subject.StartsWith("回复：")?parent.Subject:"回复："+parent.Subject,body},transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct);
    }
    public async Task SendMessageAsync(SendPlatformMessage request,string subject,string recipient,string fromName,CancellationToken ct)
        =>await SendMessagesAsync(request,subject,[recipient],fromName,ct);
    internal async Task<string> FormalLetterRecipientAsync(Guid contact,string subject,Guid? person,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);
        var row=await RequireAcceptedContactAsync(db,null,contact,subject,person??Guid.Empty,ct);
        return row.Sender==subject?row.Recipient:row.Sender;
    }
    public async Task SendMessagesAsync(SendPlatformMessage request,string subject,IReadOnlyList<string> recipients,string fromName,CancellationToken ct,Guid? senderPerson=null)
    {
        var title=request.Subject?.Trim()??"";
        var body=request.Text?.Trim()??"";
        if(request.Id==Guid.Empty||title.Length is 0 or >500||body.Length is 0 or >4000)
            throw new ShopRegistrationException("请填写标题（1 至 500 字）和内容（1 至 4000 字）。",400);
        await using var connection=new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction=(NpgsqlTransaction)await connection.BeginTransactionAsync(ct);
        await LockApplicationAsync(connection,transaction,"message:"+request.Id,ct);
        if(request.ApplicationId.HasValue)await LockApplicationAsync(connection,transaction,"review-summary:"+request.ApplicationId,ct);
        var targets=recipients.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if(request.ContactId is {} contactId)
        {
            if(request.ExpectedSenderSubject!=subject||request.ApplicationId.HasValue||request.ShopId.HasValue||request.DistrictId.HasValue)
                throw new ShopRegistrationException("正式信件的账号或收件上下文已改变，请重新打开。",409);
            var contact=await RequireAcceptedContactAsync(connection,transaction,contactId,subject,senderPerson??Guid.Empty,ct);
            var recipient=contact.Sender==subject?contact.Recipient:contact.Sender;
            if(targets.Length!=1||targets[0]!=recipient)throw new ShopRegistrationException("联系人收件账号已改变，请重新核对。",409);
        }
        else if(request.DistrictId.HasValue||request.ShopId.HasValue&&request.ExpectedRecipientPerson.HasValue)
        {
            if(request.ExpectedSenderSubject!=subject)throw new ShopRegistrationException("登录账号已改变，请重新打开卡片留言。",409);
            if(request.ApplicationId.HasValue)throw new ShopRegistrationException("卡片留言不能同时用于申请审核。",400);
            var contact=await ResolveMessageCardContactAsync(connection,transaction,request.ShopId,request.DistrictId,ct);
            if(request.ExpectedRecipientPerson!=contact.PersonId)throw new ShopRegistrationException("店主或团长已变更，请重新打开服务卡片并核对收件方。",409);
            targets=[request.DistrictId.HasValue?contact.PersonId.ToString("D"):contact.Subject!];
        }
        else if(request.ShopId is {} shopId)
        {
            if(request.ExpectedSenderSubject!=subject)throw new ShopRegistrationException("登录账号已改变，请重新打开店铺留言。",409);
            if(request.ApplicationId.HasValue)throw new ShopRegistrationException("店铺留言不能同时用于申请审核。",400);
            // Resolve the recipient on the server; the caller cannot redirect a shop's message.
            var owner=await connection.ExecuteScalarAsync<string?>(new CommandDefinition("""
                SELECT COALESCE(NULLIF(s.OwnerSubject,''),
                    (SELECT a.ApplicantSubject FROM dbo.ShopApplication a WHERE a.ShopId=s.Id AND a.Status=2 ORDER BY a.CreatedOnUtc DESC LIMIT 1))
                FROM dbo.Shop s JOIN dbo.Person p ON p.Id=s.OwnerId
                WHERE s.Id=@shopId AND NOT s.IsDisabled AND s.DatabaseProvisioningStatus=2 AND p.Active AND NOT p.Deleted
                """,new{shopId},transaction,cancellationToken:ct));
            if(string.IsNullOrWhiteSpace(owner))throw new ShopRegistrationException("本店暂时无法接收留言，请尝试电话或微信联系。",409);
            targets=[owner];
        }
        if(targets.Length==0)throw new ShopRegistrationException("请填写收件人用户名。",400);
        var files=request.Attachments??[];
        if(request.ApplicationId is {} applicationId)
        {
            var applicant=await connection.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT ApplicantSubject FROM dbo.ShopApplication WHERE Id=@applicationId;",new{applicationId},transaction,cancellationToken:ct));
            if(applicant is null||targets.Length!=1||targets[0]!=applicant)throw new ShopRegistrationException("审核私信收件人必须是该申请的申请账号。",409);
        }
        var bytes=request.ContactId.HasValue?System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{targets,title,body,files,request.ContactId}):request.DistrictId.HasValue?System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{targets,title,body,files,request.DistrictId}):request.ShopId.HasValue?System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{targets,title,body,files,request.ShopId}):request.ApplicationId.HasValue?System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{targets,title,body,files,request.ApplicationId}):System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{targets,title,body,files});
        var hash=System.Security.Cryptography.SHA256.HashData(bytes);
        var existing=await connection.QuerySingleOrDefaultAsync<SendBatch>(new CommandDefinition(
            "SELECT FromSubject,RequestHash FROM dbo.PlatformMessageSendBatch WHERE Id=@id;",new{id=request.Id},transaction,cancellationToken:ct));
        if(existing is not null)
        {
            if(existing.FromSubject!=subject||!existing.RequestHash.SequenceEqual(hash))
                throw new ShopRegistrationException("该发送请求已使用，请刷新后重试。",409);
            await transaction.CommitAsync(ct);return;
        }
        if(request.ApplicationId is {} reviewId&&await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT CAST(COUNT(*) AS integer) FROM dbo.ShopApplicationReviewNotice WHERE ApplicationId=@reviewId;",new{reviewId},transaction,cancellationToken:ct))>0)
            throw new ShopRegistrationException("本次申请的审核问题已汇总发送，请查看已有会话和回复，无需逐项重复发信。",409);
        var limit=await connection.ExecuteScalarAsync<long>(new CommandDefinition("SELECT MaxAttachmentBytes FROM dbo.PlatformMessageSettings WHERE Id=1 FOR SHARE;",transaction:transaction,cancellationToken:ct));
        ValidateMessageFiles(files,limit);
        await connection.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.PlatformMessageSendBatch VALUES(@id,@subject,@hash);",new{id=request.Id,subject,hash},transaction,cancellationToken:ct));
        for(var i=0;i<targets.Length;i++)
        {
            var id=i==0?request.Id:Guid.NewGuid();var recipient=targets[i];
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.PlatformPrivateMessage(Id,ThreadId,FromSubject,FromName,ToSubject,ToPersonGuid,Subject,Text,ApplicationId,ShopId)
                VALUES(@id,@id,@subject,@fromName,@recipient,@toPerson,@title,@body,@ApplicationId,@ShopId);
                """,new{id,subject,fromName,recipient=request.DistrictId.HasValue?null:recipient,toPerson=request.DistrictId.HasValue?request.ExpectedRecipientPerson:null,title,body,request.ApplicationId,request.ShopId},transaction,cancellationToken:ct));
            foreach(var file in files)
                await connection.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.PlatformMessageAttachment(Id,MessageId,FileName,Content) VALUES(@attachmentId,@id,@FileName,@Content);",
                    new{attachmentId=Guid.NewGuid(),id,file.FileName,file.Content},transaction,cancellationToken:ct));
        }
        if(request.ApplicationId is {} summaryId)
            await connection.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.ShopApplicationReviewNotice(ApplicationId,MessageId) VALUES(@summaryId,@id);",new{summaryId,id=request.Id},transaction,cancellationToken:ct));
        await transaction.CommitAsync(ct);
    }
    private sealed record SendBatch(string FromSubject,byte[] RequestHash);
    private sealed record SentIdentity(string FromSubject,string ToSubject,string Subject,string Text,Guid? ReplyToMessageId);
    private sealed record MessageRoute(Guid ThreadId,int? ShopId,string? FromSubject,Guid? FromPersonGuid,string Subject,Guid? ApplicationId);
    private sealed record ReplyIdentity(Guid? ReplyToMessageId,string? FromSubject,string Text);
}

public static class PlatformMessageEndpoints
{
    public static void MapPlatformMessages(this WebApplication app)
    {
        var group=app.MapGroup("/api/messages").RequireAuthorization();
        group.AddEndpointFilter(async(context,next)=>
        {
            context.HttpContext.Response.Headers.CacheControl="no-store";
            if(context.HttpContext.User.IsInRole("Guests")||string.IsNullOrWhiteSpace(Subject(context.HttpContext)))return Results.Forbid();
            var denied=await PlatformMessageAccess.CheckAsync(context.HttpContext);
            if(denied is not null)return denied;
            try{return await next(context);}catch(ShopRegistrationException ex){return Results.Problem(ex.Message,statusCode:ex.StatusCode);}
        });
        group.MapGet("/unread-count", async (HttpContext context, PlatformAdminRepository repository, CancellationToken ct) =>
        {
            var subject = Subject(context)!;
            await repository.RecordMessagePresenceAsync(subject, ct);
            return Results.Ok(await repository.GetUnreadMessagesAsync(subject, Person(context), ct));
        });
        group.MapPost("",async(SendPlatformMessage request,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            if(request.Id==Guid.Empty||string.IsNullOrWhiteSpace(request.Subject)||request.Subject.Trim().Length>500||string.IsNullOrWhiteSpace(request.Text)||request.Text.Trim().Length>4000)
                throw new ShopRegistrationException("请填写标题（1 至 500 字）和内容（1 至 4000 字）。",400);
            var recipients=new List<string>();
            if(request.ContactId is {} contactId)
            {
                var recipient=await repository.FormalLetterRecipientAsync(contactId,Subject(context)!,Person(context),ct);
                recipients.Add((await PlatformMessageAccess.ResolveRecipientAsync("",context,recipient)).Subject);
            }
            else if(request.ShopId.HasValue||request.DistrictId.HasValue)
            {
                if(request.ApplicationId.HasValue)throw new ShopRegistrationException("店铺留言不能同时用于申请审核。",400);
                // The repository resolves and validates the current shop owner under its transaction.
            }
            else if(request.ApplicationId is {} applicationId)
            {
                if(!await IsReviewerAsync(context,repository,ct))return Results.Forbid();
                recipients.Add((await repository.GetApplicationAsync(applicationId,ct)).ApplicantSubject);
            }
            else foreach(var userName in MessageRecipientNames.Parse(request.RecipientUserName))
            {
                try{recipients.Add((await PlatformMessageAccess.ResolveRecipientAsync(userName,context)).Subject);}
                catch(ShopRegistrationException ex)when(ex.StatusCode==400){throw new ShopRegistrationException($"收件人“{userName}”不存在或无法接收私信，尚未发送给任何人。",400);}
            }
            var name=context.User.FindFirst("preferred_username")?.Value??context.User.Identity?.Name??"用户";
            await repository.SendMessagesAsync(request,Subject(context)!,recipients,name,ct,Person(context));
            return Results.Ok(true);
        });
        group.MapGet("",async(HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>Results.Ok(await repository.GetMessagesAsync(Subject(context)!,Person(context),ct)));
        group.MapGet("/settings",async(PlatformAdminRepository repository,CancellationToken ct)=>Results.Ok(await repository.GetMessageSettingsAsync(ct)));
        group.MapGet("/shop-applications/{id:guid}",async(Guid id,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            if(!await IsReviewerAsync(context,repository,ct))return Results.Forbid();
            await repository.GetApplicationAsync(id,ct);
            return Results.Ok(await repository.GetApplicationMessagesAsync(id,Subject(context)!,Person(context),ct));
        });
        group.MapGet("/contacts",async(HttpContext context,CancellationToken ct)=>Results.Ok(await PlatformMessageAccess.GetContactsAsync(context)));
        group.MapGet("/contact-targets/shops/{id:int}",async(int id,PlatformAdminRepository repository,CancellationToken ct)=>Results.Ok(await repository.GetMessageCardContactAsync(id,null,ct)));
        group.MapGet("/contact-targets/districts/{id:guid}",async(Guid id,PlatformAdminRepository repository,CancellationToken ct)=>Results.Ok(await repository.GetMessageCardContactAsync(null,id,ct)));
        group.MapPost("/inbox/clear",async(ClearMessageInbox request,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
            Results.Ok(await repository.ClearMessageInboxAsync(request,Subject(context)!,Person(context),ct)));
        group.MapGet("/attachments/{id:guid}",async(Guid id,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            var file=await repository.GetMessageAttachmentAsync(id,Subject(context)!,Person(context),ct);
            return file is null?Results.NotFound():Results.Ok(file);
        });
        group.MapPut("/settings",async(MessageSettings request,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            if(!context.User.HasClaim("scope","platform-admin")||Person(context) is not {} person||!await repository.IsPlatformAdminAsync(person,ct))return Results.Forbid();
            await repository.SetMessageSettingsAsync(request,ct);return Results.Ok(request);
        });
        group.MapGet("/threads/{id:guid}",async(Guid id,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>Results.Ok(await repository.GetMessageThreadAsync(id,Subject(context)!,Person(context),ct)));
        group.MapPut("/threads/{id:guid}/read",async(Guid id,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>Results.Ok(await repository.ReadMessageThreadAsync(id,Subject(context)!,Person(context),ct)));
        group.MapPost("/{id:guid}/replies",async(Guid id,ReplyPlatformMessage request,HttpContext context,PlatformAdminRepository repository,CancellationToken ct)=>
        {
            var name=context.User.FindFirst("preferred_username")?.Value??context.User.Identity?.Name??"用户";
            await repository.ReplyMessageAsync(id,request,Subject(context)!,Person(context),name,ct);
            return Results.Ok(true);
        });
    }
    private static string? Subject(HttpContext context)=>context.User.FindFirst("sub")?.Value??context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private static Task<bool> IsReviewerAsync(HttpContext context,PlatformAdminRepository repository,CancellationToken ct)
        =>context.User.HasClaim("scope","platform-admin")&&Person(context) is {} person?repository.IsPlatformAdminAsync(person,ct):Task.FromResult(false);
    private static Guid? Person(HttpContext context)=>Guid.TryParse(context.User.FindFirst("global_person_id")?.Value,out var id)?id:null;
}
