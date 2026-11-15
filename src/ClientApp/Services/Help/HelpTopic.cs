#nullable enable
namespace eShop.ClientApp.Services.Help;

public sealed record HelpTopic(string Key, string Title, string Summary, HelpBlock[] Blocks,
    string[] Keywords, string[] Roles, int MinFeatureVersion, string[] RelatedKeys);

public abstract record HelpBlock;
public sealed record HelpHeading(string Text) : HelpBlock;
public sealed record HelpParagraph(string Text) : HelpBlock;
public sealed record HelpSteps(string[] Steps) : HelpBlock;
public sealed record HelpBullets(string[] Items) : HelpBlock;
public sealed record HelpWarning(string Text) : HelpBlock;
public sealed record HelpExample(string Text) : HelpBlock;

public sealed record HelpContext(string PageKey, string? SectionKey, string? Role, int FeatureVersion,
    int WriteMode, int? PeriodStatus, string? ErrorCode)
{
    public static HelpContext Unselected { get; } = new(HelpKeys.General, null, null, 0, 0, null, null)
    {
        IsCatalog = true
    };

    internal bool IsCatalog { get; private init; }
}

public static class HelpRoles
{
    public const string Owner = "Owner";
    public const string Accountant = "Accountant";
    public const string Viewer = "Viewer";
    public const string Cashier = "Cashier";
    public const string Purchaser = "Purchaser";
    public const string Warehouse = "Warehouse";
}

public enum HelpCategory { Pages, Glossary, Guides }
