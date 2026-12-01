using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace eShop.ServiceDefaults;

// Dedicated, short-lived server-to-server authorization. Never issued to the client.
public sealed record CommunityAccountExecution(Guid Actor, Guid Person, bool Active, string Reason, Guid DecisionId, long Expires)
{
    private static byte[]? Key(IConfiguration configuration)
    {
        var root = configuration["CommunityCaptains:ExecutionKey"] ?? configuration["Identity:IntrospectionSecret"];
        return string.IsNullOrWhiteSpace(root) || root.Length < 32 ? null :
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(root), "eShop/community/account-execution/v1"u8);
    }
    public string? Sign(IConfiguration configuration)
    {
        var key = Key(configuration);
        return key is null ? null : Convert.ToHexString(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(this)));
    }
    public bool Verify(IConfiguration configuration, string signature, DateTimeOffset now)
    {
        if (Actor == Guid.Empty || Person == Guid.Empty || DecisionId == Guid.Empty || string.IsNullOrWhiteSpace(Reason) || Reason.Length > 2000 ||
            Expires < now.ToUnixTimeSeconds() || Expires > now.AddMinutes(5).ToUnixTimeSeconds()) return false;
        var expected = Sign(configuration);
        return expected is not null && signature.Length == expected.Length &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature));
    }
}
