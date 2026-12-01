using eShop.Chat;

namespace eShop.WebApp.Services.Commerce;

public static class WebContactInvitationLinks
{
    public static (string Share, string Preview) Create(IConfiguration configuration, Uri requestOrigin, ContactCode card)
    {
        var id = ContactInvitations.Id(card.Code);
        var configured = configuration["PublicSite:BaseUrl"];
        var preview = ContactInvitations.Link(string.IsNullOrWhiteSpace(configured)
            ? requestOrigin.GetLeftPart(UriPartial.Authority) : configured, id);

        // A local WebApp is useful for previewing, but localhost is not a recipient's site.
        // The backend owns the public invite origin and serves the same card token there.
        if (string.IsNullOrWhiteSpace(configured) && requestOrigin.IsLoopback &&
            Uri.TryCreate(card.InviteUrl, UriKind.Absolute, out var publicLink) &&
            publicLink.Scheme == Uri.UriSchemeHttps && !publicLink.IsLoopback &&
            ContactInvitations.TryCode(card.InviteUrl, out var publicCode) &&
            string.Equals(publicCode, card.Code, StringComparison.OrdinalIgnoreCase))
            return (publicLink.AbsoluteUri, preview);

        return (preview, preview);
    }
}
