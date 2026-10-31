using CommunityToolkit.Mvvm.Messaging.Messages;

namespace eShop.ClientApp.Messages;

public class NotificationCountChangedMessage(int count) : ValueChangedMessage<int>(count);
