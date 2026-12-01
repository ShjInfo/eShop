namespace eShop.WebApp.Services.Commerce;

public sealed record WebMessagePresence(string State, string Label, string? Elapsed)
{
    public static WebMessagePresence Display(DateTime? lastSeenUtc)
    {
        if (lastSeenUtc is null) return new("unknown", "在线状态未知", null);
        var elapsed = DateTime.UtcNow - lastSeenUtc.Value;
        if (elapsed < TimeSpan.FromSeconds(75)) return new("online", "在线", null);
        var text = elapsed.TotalMinutes < 60 ? $"{(int)elapsed.TotalMinutes}分钟前"
            : elapsed.TotalHours < 24 ? $"{(int)elapsed.TotalHours}小时前"
            : $"{(int)elapsed.TotalDays}天前";
        return new("offline", $"离线，最近在线于{text}", text);
    }
}
