namespace eShop.Identity.API.Models
{
    // Add profile data for application users by adding properties to the ApplicationUser class
    public class ApplicationUser : IdentityUser
    {
        public bool DiscoverContacts { get; set; }
        public bool AllowPhoneDiscovery { get; set; }
        public int ContactDiscoveryConsentVersion { get; set; }
        public Guid? ContactDiscoveryVisibilityVersion { get; set; }
        public DateTime? ContactDiscoveryBudgetDate { get; set; }
        public int ContactDiscoveryBudgetCount { get; set; }
        public DateTime? ContactDiscoveryLastRun { get; set; }
        public bool PasswordResetRequired { get; set; }
        public DateTime LastActivityAt { get; set; } = DateTime.UtcNow;
        public DateTime? GuestExpiresAt { get; set; }
        public DateTime? LastUsernameChangedAt { get; set; }
        public Guid? AddressId { get; set; }
        public DateTime? FirstActivedTime { get; set; }
        public string MachineId { get; set; }
        public DateTime? RegisteredAt { get; set; }
        public TimeSpan AccTimeSpan { get; set; } = TimeSpan.Zero;
        [Required]
        public string CardNumber { get; set; }
        [Required]
        public string SecurityNumber { get; set; }
        [Required]
        [RegularExpression(@"(0[1-9]|1[0-2])\/[0-9]{2}", ErrorMessage = "Expiration should match a valid MM/YY value")]
        public string Expiration { get; set; }
        [Required]
        public string CardHolderName { get; set; }
        public int CardType { get; set; }
        [Required]
        public string Name { get; set; }
        [Required]
        public string LastName { get; set; }
    }
}
