namespace eShop.Identity.API.Services
{
    public class ProfileService : IProfileService
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly AccountIdentityDirectory _directory;

        public ProfileService(UserManager<ApplicationUser> userManager, AccountIdentityDirectory directory = null)
        {
            _userManager = userManager;
            _directory = directory;
        }

        public async Task GetProfileDataAsync(ProfileDataRequestContext context)
        {
            var subject = context.Subject ?? throw new ArgumentNullException(nameof(context.Subject));

            var subjectId = subject.Claims.Where(x => x.Type == "sub").FirstOrDefault()?.Value;

            var user = await _userManager.FindByIdAsync(subjectId);
            if (user == null)
                throw new ArgumentException("Invalid subject identifier");

            var claims = await GetClaimsFromUserAsync(user);
            context.IssuedClaims = claims.ToList();
        }

        public async Task IsActiveAsync(IsActiveContext context)
        {
            var subject = context.Subject ?? throw new ArgumentNullException(nameof(context.Subject));

            var subjectId = subject.Claims.Where(x => x.Type == "sub").FirstOrDefault()?.Value;
            var user = await _userManager.FindByIdAsync(subjectId);

            context.IsActive = false;

            if (user != null && !user.PasswordResetRequired)
            {
                if (_userManager.SupportsUserSecurityStamp)
                {
                    var security_stamp = subject.Claims.Where(c => c.Type == "security_stamp").Select(c => c.Value).SingleOrDefault();
                    if (security_stamp != null)
                    {
                        var db_security_stamp = await _userManager.GetSecurityStampAsync(user);
                        if (db_security_stamp != security_stamp)
                            return;
                    }
                }

                context.IsActive =
                    !user.LockoutEnabled ||
                    !user.LockoutEnd.HasValue ||
                    user.LockoutEnd <= DateTime.UtcNow;
            }
        }

        private async Task<IEnumerable<Claim>> GetClaimsFromUserAsync(ApplicationUser user)
        {
            var roles = await _userManager.GetRolesAsync(user);
            var isGuest = roles.Any(role => string.Equals(role, "Guests", StringComparison.OrdinalIgnoreCase));
            var claims = new List<Claim>
            {
                new Claim(JwtClaimTypes.Subject, user.Id),
            };
            if (isGuest) claims.Add(new Claim("guest", "true"));
            if (!string.IsNullOrWhiteSpace(user.SecurityStamp))
                claims.Add(new Claim("security_stamp", user.SecurityStamp));
            if (!isGuest)
            {
                claims.Add(new Claim(JwtClaimTypes.PreferredUserName, user.UserName));
                claims.Add(new Claim(JwtRegisteredClaimNames.UniqueName, user.UserName));
            }
            claims.AddRange(roles.Select(role => new Claim(JwtClaimTypes.Role, role)));
            if (!string.IsNullOrWhiteSpace(user.Name))
                claims.Add(new Claim(JwtClaimTypes.Name, user.Name));
            if (!string.IsNullOrWhiteSpace(user.LastName))
                claims.Add(new Claim("last_name", user.LastName));
            if (user.AddressId.HasValue)
                claims.Add(new Claim("address_id", user.AddressId.Value.ToString("D")));

            // A platform administrator binds this claim to the matching dbo.Person.PersonGuid.
            // It is stable across username changes and is used by Shop.API for owner authorization.
            var globalPersonClaim = _directory is null ? (await _userManager.GetClaimsAsync(user))
                .SingleOrDefault(claim => claim.Type == "global_person_id")
                : new Claim("global_person_id", (await _directory.EnsureAsync(user)).ToString("D"));
            if (Guid.TryParse(globalPersonClaim?.Value, out var globalPersonId)
                && globalPersonId != Guid.Empty)
            {
                claims.Add(new Claim("global_person_id", globalPersonId.ToString("D")));
            }

            var machineClaim = (await _userManager.GetClaimsAsync(user))
                .SingleOrDefault(claim => claim.Type == "machine_id");
            if (!string.IsNullOrWhiteSpace(machineClaim?.Value))
                claims.Add(new Claim("machine_id", machineClaim.Value));

            if (_userManager.SupportsUserEmail)
            {
                claims.AddRange(new[]
                {
                    new Claim(JwtClaimTypes.Email, user.Email ?? string.Empty),
                    new Claim(JwtClaimTypes.EmailVerified, user.EmailConfirmed ? "true" : "false", ClaimValueTypes.Boolean)
                });
            }

            if (_userManager.SupportsUserPhoneNumber && !string.IsNullOrWhiteSpace(user.PhoneNumber))
            {
                claims.AddRange(new[]
                {
                    new Claim(JwtClaimTypes.PhoneNumber, user.PhoneNumber),
                    new Claim(JwtClaimTypes.PhoneNumberVerified, user.PhoneNumberConfirmed ? "true" : "false", ClaimValueTypes.Boolean)
                });
            }

            return claims;
        }
    }
}

