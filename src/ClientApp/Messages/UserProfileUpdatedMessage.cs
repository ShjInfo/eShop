namespace eShop.ClientApp.Messages;

public sealed class UserProfileUpdatedMessage(bool catalogAlreadyRefreshed = false)
{
    public bool CatalogAlreadyRefreshed { get; } = catalogAlreadyRefreshed;
}
