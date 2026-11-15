using CommunityToolkit.Mvvm.Messaging.Messages;

namespace eShop.ClientApp.Messages;

public class NotificationCountChangedMessage(int count, string subject = null) : ValueChangedMessage<int>(count)
{
    public string Subject { get; } = subject;
}
