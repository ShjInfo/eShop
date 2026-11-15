#nullable enable
namespace eShop.ClientApp.Services.Help;

public sealed class HelpService
{
    public HelpTopic Resolve(HelpContext context, int? statusCode = null) =>
        ResolveError(context, statusCode)
        ?? Find(SectionKey(context), context)
        ?? Find(context.PageKey, context)
        ?? Find(context.Role is null ? null : $"role/{context.Role}", context)
        ?? HelpCatalog.Find(HelpKeys.General)!;

    public HelpTopic? Find(string? key, HelpContext context)
    {
        var topic = HelpCatalog.Find(key);
        return topic is not null && (context.IsCatalog || (context.FeatureVersion >= topic.MinFeatureVersion
            && (topic.Roles.Length == 0 || topic.Roles.Contains(context.Role, StringComparer.Ordinal))))
            ? topic : null;
    }

    public HelpTopic[] Search(HelpContext context, HelpCategory category, string? query)
    {
        var tokens = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return HelpCatalog.All.Where(topic => InCategory(topic.Key, category, context.IsCatalog) && Find(topic.Key, context) is not null
            && tokens.All(token => topic.Title.Contains(token, StringComparison.OrdinalIgnoreCase)
                || topic.Summary.Contains(token, StringComparison.OrdinalIgnoreCase)
                || topic.Keywords.Any(keyword => keyword.Contains(token, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
    }

    private static bool InCategory(string key, HelpCategory category, bool isCatalog) => category switch
    {
        HelpCategory.Glossary => key.StartsWith("term/", StringComparison.Ordinal),
        HelpCategory.Guides => key.StartsWith("guide/", StringComparison.Ordinal),
        HelpCategory.Pages when isCatalog => key is HelpKeys.General or HelpKeys.Cashflow or HelpKeys.Analysis
            or HelpKeys.Accounting or HelpKeys.Vouchers or HelpKeys.Reports or HelpKeys.Close,
        HelpCategory.Pages => key == HelpKeys.General || key.StartsWith("shop-finance-", StringComparison.Ordinal),
        _ => false
    };

    public HelpTopic[] Related(HelpTopic topic, HelpContext context) =>
        topic.RelatedKeys.Select(key => Find(key, context)).OfType<HelpTopic>().ToArray();

    public HelpTopic ResolveFailure(HelpContext context, int? statusCode = null) =>
        ResolveError(context, statusCode) ?? HelpCatalog.Find(HelpKeys.Validation)!;

    public HelpTopic? WriteRestriction(HelpContext context, bool hasPermission, int minimumVersion,
        bool requiresPeriod = false, bool allowClosedPeriod = false)
    {
        if (context.FeatureVersion < minimumVersion)
            return Find(HelpKeys.FeatureUnavailable, context);
        if (!hasPermission)
            return Find(HelpKeys.ReadOnly, context);
        if (context.WriteMode != 0)
            return Find(HelpKeys.WritePaused, context);
        if (requiresPeriod && context.PeriodStatus is null)
            return Find(HelpKeys.PeriodMissing, context);
        return !allowClosedPeriod && context.PeriodStatus == 1 ? Find(HelpKeys.PeriodClosed, context) : null;
    }

    private HelpTopic? ResolveError(HelpContext context, int? statusCode) =>
        Find(context.ErrorCode, context)
        ?? (context.ErrorCode?.StartsWith("untrusted_", StringComparison.Ordinal) == true
            ? Find(HelpKeys.Untrusted, context) : null)
        ?? Find(statusCode switch
        {
            400 => HelpKeys.Validation,
            403 => HelpKeys.ReadOnly,
            409 => HelpKeys.Conflict,
            423 => HelpKeys.WritePaused,
            503 => HelpKeys.Unavailable,
            _ => null
        }, context);

    private static string? SectionKey(HelpContext context) =>
        string.IsNullOrWhiteSpace(context.SectionKey) ? null : $"{context.PageKey}/{context.SectionKey}";
}
