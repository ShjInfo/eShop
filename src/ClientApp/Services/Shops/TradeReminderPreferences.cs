using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eShop.ClientApp.Services.Identity;

namespace eShop.ClientApp.Services.Shops;

public interface ITradeReminderPreferences
{
    bool Enabled(CustomerContext.Scope scope);
    void SetEnabled(CustomerContext.Scope scope, bool enabled);
}

// Device-local opt-in only. It never implies delivery when the app or page is closed.
public sealed class TradeReminderPreferences(IPreferences preferences) : ITradeReminderPreferences
{
    private static string Key(CustomerContext.Scope scope) => "trade-reminders.enabled." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { scope.Environment, scope.UserId }))));

    public bool Enabled(CustomerContext.Scope scope) =>
        scope.IsAuthenticated && preferences.Get(Key(scope), false);

    public void SetEnabled(CustomerContext.Scope scope, bool enabled)
    {
        if (scope.IsAuthenticated) preferences.Set(Key(scope), enabled);
    }
}
