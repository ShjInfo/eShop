#nullable enable
namespace eShop.ClientApp.Models.Shops;

public sealed record RegisterShopRequest(
    string Name, Guid OwnerGlobalPersonId, int ShopCategoryId, int StorageId, int AddressId,
    string Url, bool SslEnabled, string? SecureUrl, string? Hosts,
    string? ShortDescription, string? FullDescription);

public sealed record PlatformShopSummary(
    int Id, string Name, int OwnerId, Guid ShopInstanceKey, string? DatabaseName,
    byte DatabaseProvisioningStatus, bool IsRegistered)
{
    public string DisplayName => $"#{Id} · {Name}";
    public bool IsReady => DatabaseProvisioningStatus == 2 && !string.IsNullOrWhiteSpace(DatabaseName);
    public string StatusText => DatabaseProvisioningStatus switch
    {
        0 => "已注册，等待初始化",
        1 => "数据库初始化中",
        2 when IsReady => "初始化完成，店铺可用",
        2 => "初始化结果不完整，请联系平台管理员",
        3 => "初始化失败，可重试",
        _ => "未知状态，请联系平台管理员"
    };
}

public sealed record ShopProvisioningStart(int ShopId, byte Status, bool Started, string Message);
