using System.Globalization;

namespace eShop.Messages;

public static class MessageBadgeDisplay
{
    public static string Text(int count) => count > 99 ? "..." : Math.Max(0,count).ToString(CultureInfo.InvariantCulture);
}
