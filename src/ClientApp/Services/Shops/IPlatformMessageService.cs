using eShop.ClientApp.Models.Shops;
namespace eShop.ClientApp.Services.Shops;
public interface IPlatformMessageService
{
    Task<List<PlatformMessage>> GetApplicationMessagesAsync(Guid applicationId,CancellationToken ct);
    Task<MessageContacts> GetContactsAsync(CancellationToken ct);
    Task<UnreadMessageCount> ClearInboxAsync(ClearMessageInbox request,CancellationToken ct);
    Task<MessageSettings> GetMessageSettingsAsync(CancellationToken ct);
    Task<MessageSettings> SetMessageSettingsAsync(MessageSettings request,CancellationToken ct);
    Task<MessageAttachmentFile> GetAttachmentAsync(Guid id,CancellationToken ct);
    Task<bool> SendMessageAsync(SendPlatformMessage request, CancellationToken ct);
    Task<UnreadMessageCount> GetUnreadMessageCountAsync(CancellationToken ct);
    Task<List<PlatformMessage>> GetMessagesAsync(CancellationToken ct);
    Task<List<PlatformMessage>> GetMessageThreadAsync(Guid threadId, CancellationToken ct);
    Task<UnreadMessageCount> ReadMessageThreadAsync(Guid threadId, CancellationToken ct);
    Task<bool> ReplyMessageAsync(Guid id, ReplyPlatformMessage request, CancellationToken ct);
}
