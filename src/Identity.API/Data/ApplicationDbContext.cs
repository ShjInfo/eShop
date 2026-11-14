namespace eShop.Identity.API.Data;

/// <remarks>
/// Add migrations using the following command inside the 'Identity.API' project directory:
///
/// dotnet ef migrations add [migration-name]
/// </remarks>
public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public DbSet<CustomerPasswordReset> CustomerPasswordResets { get; set; }
    public DbSet<ContactCodeChallenge> ContactCodeChallenges { get; set; }
    public DbSet<ApiValidationCredential> ApiValidationCredentials { get; set; }
    public DbSet<ClientLog> ClientLogs { get; set; }
    public DbSet<CustomerAddress> CustomerAddresses { get; set; }
    public DbSet<UsernameHistory> UsernameHistories { get; set; }
    public DbSet<AccountPersonBinding> AccountPersonBindings { get; set; }
    public DbSet<AccountSession> AccountSessions { get; set; }
    public DbSet<AccountRefreshCredential> AccountRefreshCredentials { get; set; }
    public DbSet<AccountSecurityEvent> AccountSecurityEvents { get; set; }
    public DbSet<AccountRolePermission> AccountRolePermissions { get; set; }
    public DbSet<ActivityLog> ActivityLogs { get; set; }
    public DbSet<ActivityLogType> ActivityLogTypes { get; set; }
    public DbSet<SystemLog> SystemLogs { get; set; }
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<ContactCodeChallenge>(entity=>
        {
            entity.HasKey(x=>x.Id);
            entity.Property(x=>x.Purpose).HasMaxLength(30).IsRequired();
            entity.Property(x=>x.Channel).HasMaxLength(10).IsRequired();
            entity.Property(x=>x.Destination).HasMaxLength(320).IsRequired();
            entity.Property(x=>x.CodeHash).HasMaxLength(512).IsRequired();
            entity.Property(x=>x.VerificationTokenHash).HasMaxLength(64);
            entity.HasIndex(x=>x.VerificationTokenHash).IsUnique();
            entity.HasIndex(x=>new{x.Channel,x.Destination,x.CreatedOnUtc});
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(x=>x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<CustomerPasswordReset>(entity=>
        {
            entity.HasKey(x=>x.UserId);
            entity.Property(x=>x.CodeHash).HasMaxLength(64).IsRequired();
            entity.HasOne<ApplicationUser>().WithOne().HasForeignKey<CustomerPasswordReset>(x=>x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<SystemLog>(entity=>
        {
            entity.ToTable("Log");entity.HasKey(log=>log.Id);
            entity.Property(log=>log.ShortMessage).IsRequired();
            entity.Property(log=>log.IpAddress).HasMaxLength(200);
            entity.Property(log=>log.PersonId).HasMaxLength(450);
            entity.HasIndex(log=>new{log.CreatedOnUtc,log.Id});
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(log=>log.PersonId).OnDelete(DeleteBehavior.SetNull);
        });
        builder.Entity<ActivityLog>(entity=>
        {
            entity.ToTable("ActivityLog",table=>table.HasCheckConstraint("CK_ActivityLog_StatusReason",
                "(\"OldActive\" IS NULL AND \"NewActive\" IS NULL) OR (\"OldActive\" IS NOT NULL AND \"NewActive\" IS NOT NULL AND \"OldActive\" <> \"NewActive\" AND \"Reason\" IS NOT NULL AND length(btrim(\"Reason\")) > 0)"));
            entity.HasKey(log=>log.Id);
            entity.Property(log=>log.PersonId).HasMaxLength(450).IsRequired();
            entity.Property(log=>log.UserId).HasMaxLength(450);
            entity.Property(log=>log.UserName).HasMaxLength(256);
            entity.Property(log=>log.ActorName).HasMaxLength(256);
            entity.Property(log=>log.Reason).HasMaxLength(2000);
            entity.Property(log=>log.Comment).IsRequired();
            entity.HasIndex(log=>log.OperationId).IsUnique();
            entity.HasIndex(log=>new{log.UserId,log.CreatedOnUtc});
            entity.HasIndex(log=>new{log.PersonId,log.CreatedOnUtc});
            entity.HasOne<ActivityLogType>().WithMany().HasForeignKey(log=>log.ActivityLogTypeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(log=>log.PersonId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ActivityLogType>(entity=>
        {
            entity.ToTable("ActivityLogType");entity.HasKey(type=>type.Id);
            entity.Property(type=>type.SystemKeyword).HasMaxLength(100).IsRequired();
            entity.Property(type=>type.Name).HasMaxLength(200).IsRequired();
            entity.HasIndex(type=>type.SystemKeyword).IsUnique();
            entity.HasData(new ActivityLogType{Id=1,SystemKeyword=ActivityLogType.CustomerStatusKeyword,Name="客户状态变更",Enabled=true});
            entity.HasData(new ActivityLogType{Id=2,SystemKeyword=ActivityLogType.CustomerPasswordResetKeyword,Name="客户密码手工复位",Enabled=true});
        });
        builder.Entity<ApiValidationCredential>().HasKey(x => x.Name);
        builder.Entity<ApiValidationCredential>().Property(x => x.SecretHash).IsRequired();
        builder.Entity<AccountRolePermission>().HasKey(x=>new{x.RoleId,x.Scope});
        builder.Entity<AccountRolePermission>().Property(x=>x.Scope).HasMaxLength(80);
        builder.Entity<AccountRolePermission>().HasOne<IdentityRole>().WithMany().HasForeignKey(x=>x.RoleId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<AccountPersonBinding>().HasKey(x => x.UserId);
        builder.Entity<AccountPersonBinding>().HasIndex(x => x.PersonGuid).IsUnique();
        builder.Entity<AccountPersonBinding>().HasOne<ApplicationUser>().WithOne().HasForeignKey<AccountPersonBinding>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<AccountSession>().HasKey(x => x.Id);
        builder.Entity<AccountSession>().Property(x => x.UserId).IsRequired();
        builder.Entity<AccountSession>().Property(x => x.MachineId).HasMaxLength(200).IsRequired();
        builder.Entity<AccountSession>().Property(x => x.SecurityStamp).IsRequired();
        builder.Entity<AccountSession>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<AccountSession>().HasIndex(x => x.UserId);
        builder.Entity<AccountRefreshCredential>().HasKey(x => x.Hash);
        builder.Entity<AccountRefreshCredential>().Property(x => x.Hash).HasMaxLength(64);
        builder.Entity<AccountRefreshCredential>().HasOne<AccountSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<AccountRefreshCredential>().HasIndex(x => x.SessionId);
        builder.Entity<AccountSecurityEvent>().HasKey(x=>x.Id);
        builder.Entity<AccountSecurityEvent>().Property(x=>x.Kind).HasMaxLength(80).IsRequired();
        builder.Entity<AccountSecurityEvent>().Property(x=>x.Details).HasMaxLength(2000);
        builder.Entity<AccountSecurityEvent>().Property(x=>x.ObservedDevice).HasMaxLength(200);
        builder.Entity<AccountSecurityEvent>().HasIndex(x=>new{x.UserId,x.OccurredOnUtc});
        builder.Entity<AccountSecurityEvent>().HasIndex(x=>x.SessionId);
        builder.Entity<CustomerAddress>().HasIndex(x => x.CustomerId);
        builder.Entity<CustomerAddress>().HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<UsernameHistory>().HasIndex(x => new { x.UserId, x.ChangedAt });
        builder.Entity<UsernameHistory>().HasIndex(x => x.UserName).IsUnique();
        // Customize the ASP.NET Identity model and override the defaults if needed.
        // For example, you can rename the ASP.NET Identity table names and more.
        // Add your customizations after calling base.OnModelCreating(builder);
    }
}
