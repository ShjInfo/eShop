using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace eShop.ServiceDefaults;

public static class PosCustomerServiceCredential
{
    public static bool Matches(IConfiguration configuration, string supplied, DateTimeOffset now)
    {
        if (supplied.Length is <32 or >512) return false;
        var current=Get(configuration);
        if(string.IsNullOrWhiteSpace(current)||current.Length<32)return false;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        static bool Same(string? expected, byte[] hash) => !string.IsNullOrWhiteSpace(expected) && expected.Length >= 32 &&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), hash);
        if (Same(current, hash)) return true;
        // Rotation grace is explicit and expires; absence of an expiry never enables the old key.
        return DateTimeOffset.TryParse(configuration["PosCustomerLookup:PreviousKeyExpiresOnUtc"],
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var until) &&
            now < until && Same(configuration["PosCustomerLookup:PreviousKey"], hash);
    }

    public static string? Get(IConfiguration configuration)
    {
        var configured=configuration["PosCustomerLookup:Key"];
        if(!string.IsNullOrWhiteSpace(configured))return configured;
        var root=configuration["Identity:IntrospectionSecret"];
        return string.IsNullOrWhiteSpace(root)||root.Length<32?null:
            Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(root),"eShop/POS/customer-identity/v1"u8));
    }
}
