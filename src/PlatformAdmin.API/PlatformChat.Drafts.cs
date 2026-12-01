using Dapper;
using eShop.Chat;
using Npgsql;
namespace eShop.PlatformAdmin.API;

public sealed partial class PlatformAdminRepository
{
    public async Task<ChatDraft> ChatDraftAsync(Guid id,string actor,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);
        await ChatRouteAsync(db,null,id,actor,false,ct);
        var draft=await db.QuerySingleOrDefaultAsync<ChatDraft>(new CommandDefinition("SELECT Revision,Text,RequestId FROM dbo.PlatformChatDraft WHERE ConversationId=@id AND Subject=@actor",new{id,actor},cancellationToken:ct))??new(0,"",Guid.NewGuid());
        // A lost send acknowledgement must not restore an already delivered message as a fresh draft.
        var delivered=await db.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT 1 FROM dbo.PlatformPrivateMessage WHERE Id=@RequestId AND ThreadId=@id AND FromSubject=@actor)",new{id,actor,draft.RequestId},cancellationToken:ct));
        return delivered?draft with{Text="",RequestId=Guid.NewGuid()}:draft;
    }
    public async Task<ChatDraft> SaveChatDraftAsync(Guid id,ChatDraft input,string actor,CancellationToken ct)
    {
        if(input.Text is null||input.Text.Length>4000||input.RequestId==Guid.Empty)throw new ShopRegistrationException("草稿最多4000字。",400);
        await using var db=new NpgsqlConnection(_connectionString);await db.OpenAsync(ct);await using var tx=await db.BeginTransactionAsync(ct);
        await ChatRouteAsync(db,tx,id,actor,false,ct);
        await LockApplicationAsync(db,tx,$"chat-draft:{id}:{actor}",ct);
        var old=await db.QuerySingleOrDefaultAsync<ChatDraft>(new CommandDefinition("SELECT Revision,Text,RequestId FROM dbo.PlatformChatDraft WHERE ConversationId=@id AND Subject=@actor",new{id,actor},tx,cancellationToken:ct));
        if((old?.Revision??0)!=input.Revision)throw new ShopRegistrationException("另一窗口已修改草稿，请复制当前文字后刷新核对。",409);
        var next=input with{Revision=input.Revision+1};
        await db.ExecuteAsync(new CommandDefinition("INSERT INTO dbo.PlatformChatDraft(ConversationId,Subject,Revision,Text,RequestId) VALUES(@id,@actor,@Revision,@Text,@RequestId) ON CONFLICT(ConversationId,Subject) DO UPDATE SET Revision=excluded.Revision,Text=excluded.Text,RequestId=excluded.RequestId",new{id,actor,next.Revision,next.Text,next.RequestId},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);return next;
    }
}
