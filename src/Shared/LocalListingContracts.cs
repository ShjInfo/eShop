namespace eShop.LocalCommerce;

public sealed record LocalListingInput(Guid RequestId, string Category, string Region, string Title,
    string Description, int Days, string Role, string? Subject, string? Location, string? Schedule,
    decimal? AmountFrom, decimal? AmountTo, string? AmountUnit, Guid? AuthorizationId);

public sealed record LocalListingDetails(string Role, string? Subject, string? Location, string? Schedule,
    decimal? AmountFrom, decimal? AmountTo, string? AmountUnit);

public sealed record LocalListing(Guid Id, string Category, string Region, string Title, string Description,
    LocalListingDetails Details, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? WithdrawnAt,
    bool CanContact, string Status);

public sealed record LocalListingCategory(string Name, string Key, string[] Roles, string[] Units)
{
    public static IReadOnlyList<LocalListingCategory> All { get; } =
    [
        new("房屋与场地出租", "housing-offer", ["owner", "agent"], ["month", "total"]),
        new("房屋与场地求租", "housing-wanted", ["seeker"], ["month", "total"]),
        new("招聘信息", "job-opening", ["employer", "agent"], ["hour", "day", "month"]),
        new("求职信息", "job-wanted", ["candidate"], ["hour", "day", "month"]),
        new("闲置转让与求购", "used-goods", ["seller", "buyer"], ["item", "total"]),
        new("回收信息", "recycling", ["owner", "collector"], ["item", "total"])
    ];

    public static bool NeedsAuthorization(string category, string role) =>
        category is "housing-offer" or "job-opening" || category == "recycling" && role == "collector";

    public static string RoleLabel(string role) => role switch
    {
        "owner" => "物主", "agent" => "代理人", "seeker" => "求租方",
        "employer" => "招聘方", "candidate" => "求职者", "seller" => "转让方",
        "buyer" => "求购方", "collector" => "回收方", _ => role
    };

    public static string UnitLabel(string unit) => unit switch
    {
        "hour" => "小时", "day" => "天", "month" => "月", "item" => "件", "total" => "总价", _ => unit
    };

    public static string PriceLabel(LocalListingDetails details) =>
        details.AmountFrom is { } low && details.AmountTo is { } high && details.AmountUnit is { } unit
            ? $"参考价 ¥{low:0.##}–{high:0.##} / {UnitLabel(unit)}"
            : "参考价未填写";

    public static string StatusLabel(string status) => status switch
    {
        "active" => "公开中", "withdrawn" => "已撤回", "expired" => "已到期", _ => "已停止公开"
    };
}
