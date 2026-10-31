using System.Text.Json.Serialization;

namespace eShop.ClientApp.Models.User;

public class UserInfo
{
    public bool IsGuest { get; set; }
    public string[] Roles { get; set; } = Array.Empty<string>();
    public string AddressId { get; set; }

    [JsonPropertyName("sub")] public string UserId { get; set; }

    [JsonPropertyName("preferred_username")]
    public string PreferredUsername { get; set; }

    [JsonPropertyName("name")] public string Name { get; set; }

    [JsonPropertyName("last_name")] public string LastName { get; set; }

    [JsonPropertyName("card_number")] public string CardNumber { get; set; }

    [JsonPropertyName("card_holder")] public string CardHolder { get; set; }

    [JsonPropertyName("card_security_number")]
    public string CardSecurityNumber { get; set; }

    [JsonPropertyName("address_city")] public string Address { get; set; }

    [JsonPropertyName("address_country")] public string Country { get; set; }

    [JsonPropertyName("address_state")] public string State { get; set; }

    [JsonPropertyName("address_street")] public string Street { get; set; }

    [JsonPropertyName("address_zip_code")] public string ZipCode { get; set; }

    [JsonPropertyName("email")] public string Email { get; set; }

    [JsonPropertyName("email_verified")] public bool EmailVerified { get; set; }

    [JsonPropertyName("phone_number")] public string PhoneNumber { get; set; }

    [JsonPropertyName("phone_number_verified")]
    public bool PhoneNumberVerified { get; set; }

    public static UserInfo Default { get; } = new();

    public bool IsGuestIdentity => IsGuest
        || (Roles?.Any(role => string.Equals(role, "Guests", StringComparison.OrdinalIgnoreCase)) ?? false)
        || (UserId?.EndsWith("-guest", StringComparison.OrdinalIgnoreCase) ?? false)
        || (PreferredUsername?.EndsWith("-guest", StringComparison.OrdinalIgnoreCase) ?? false)
        // Guest profiles intentionally have no preferred username. If the
        // provider omits both the role claim and username, retain guest state
        // from the subject instead of falling through to 未分配.
        || (!string.IsNullOrWhiteSpace(UserId)
            && string.IsNullOrWhiteSpace(PreferredUsername)
            && (Roles is null || Roles.Length == 0));

    public string PlatformRole => IsGuestIdentity
        ? "游客"
        : Roles is { Length: > 0 } ? string.Join(", ", Roles) : "未分配";

    // Single normalization point for identity data received from the backend.
    public static UserInfo UpdateModel(UserInfo model)
    {
        model ??= new UserInfo();
        return model;
    }
}
