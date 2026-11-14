using Dapper;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed record MessageAttachmentFile(string FileName,byte[] Content);
public sealed record MessageAttachmentInfo(Guid Id,string FileName,long Size);
public sealed record MessageSettings(long MaxAttachmentBytes);

public static class MessageRecipientNames
{
    public static string[] Parse(string? names)
    {
        var result=(names??"").Split(['，',',','/','|'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(result.Length==0||result.Any(x=>x.Length>256))throw new ShopRegistrationException("请填写收件人的用户名，每个用户名最多 256 字。",400);
        return result;
    }
}

public sealed partial class PlatformAdminRepository
{
    public async Task<UnreadMessageCount> ClearMessageInboxAsync(ClearMessageInbox request,string subject,Guid? person,CancellationToken ct)
    {
        var ids=request.Ids??[];
        if(!request.ReadOnly&&(ids.Length==0||ids.Length>100))throw new ShopRegistrationException("请选择要清理的收件记录（每次最多 100 条）。",400);
        await using var connection=new NpgsqlConnection(_connectionString);
        await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformPrivateMessage SET IsDeletedByRecipient=true WHERE "+RecipientSql+
            " AND IsDeletedByRecipient=false AND "+(request.ReadOnly?"IsRead=true":"Id = ANY(@ids)")+";",new{subject,person,ids},cancellationToken:ct));
        return await GetUnreadMessagesAsync(subject,person,ct);
    }
    public static void ValidateMessageFiles(MessageAttachmentFile[] files,long limit)
    {
        long total=0;
        foreach(var file in files)
        {
            if(file is null||string.IsNullOrWhiteSpace(file.FileName)||file.FileName.Length>200||file.FileName.Any(char.IsControl)
                ||file.FileName.IndexOfAny(['/', '\\', ':'])>=0||file.Content is not {Length:>0})
                throw new ShopRegistrationException("附件文件名无效或文件为空。",400);
            total+=file.Content.LongLength;
        }
        if(total>limit)throw new ShopRegistrationException($"本封私信附件总大小不能超过 {limit/1048576d:0.##} MB。",400);
    }
    public async Task<MessageSettings> GetMessageSettingsAsync(CancellationToken ct)
    {
        await using var connection=new NpgsqlConnection(_connectionString);
        return new(await connection.ExecuteScalarAsync<long>(new CommandDefinition("SELECT MaxAttachmentBytes FROM dbo.PlatformMessageSettings WHERE Id=1;",cancellationToken:ct)));
    }
    public async Task SetMessageSettingsAsync(MessageSettings request,CancellationToken ct)
    {
        if(request.MaxAttachmentBytes is <1048576 or >20971520)throw new ShopRegistrationException("附件总大小上限须在 1 至 20 MB 之间。",400);
        await using var connection=new NpgsqlConnection(_connectionString);
        await connection.ExecuteAsync(new CommandDefinition("UPDATE dbo.PlatformMessageSettings SET MaxAttachmentBytes=@MaxAttachmentBytes WHERE Id=1;",request,cancellationToken:ct));
    }
    public async Task<MessageAttachmentFile?> GetMessageAttachmentAsync(Guid id,string subject,Guid? person,CancellationToken ct)
    {
        await using var connection=new NpgsqlConnection(_connectionString);
        return await connection.QuerySingleOrDefaultAsync<MessageAttachmentFile>(new CommandDefinition(
            "SELECT a.FileName,a.Content FROM dbo.PlatformMessageAttachment a JOIN dbo.PlatformPrivateMessage m ON m.Id=a.MessageId WHERE a.Id=@id AND (("+RecipientSql+" AND IsDeletedByRecipient=false) OR ("+SenderSql+" AND IsDeletedByAuthor=false));",new{id,subject,person},cancellationToken:ct));
    }
}
