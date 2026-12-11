using Lemonkuma.Prober.Common;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Persistence;

public class ProberDbContext(DbContextOptions<ProberDbContext> options, SecretProtector protector)
    : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<App> Apps => Set<App>();
    public DbSet<Authorization> Authorizations => Set<Authorization>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<ProviderLink> ProviderLinks => Set<ProviderLink>();
    public DbSet<PersonalToken> PersonalTokens => Set<PersonalToken>();
    public DbSet<QuotaCounter> QuotaCounters => Set<QuotaCounter>();
    public DbSet<SigningKey> SigningKeys => Set<SigningKey>();
    public DbSet<AuthorizationCode> AuthorizationCodes => Set<AuthorizationCode>();
    public DbSet<DeviceCode> DeviceCodes => Set<DeviceCode>();
    public DbSet<PlayerProfile> PlayerProfiles => Set<PlayerProfile>();
    public DbSet<PlayerRecord> PlayerRecords => Set<PlayerRecord>();
    public DbSet<PendingBindingRow> PendingBindings => Set<PendingBindingRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.Property(x => x.DisplayName).HasMaxLength(64);
        });

        modelBuilder.Entity<App>(app =>
        {
            app.HasIndex(x => x.ClientId).IsUnique();
            app.Property(x => x.ClientId).HasMaxLength(64);
            app.Property(x => x.ClientSecretHash).HasMaxLength(64);
            app.Property(x => x.Name).HasMaxLength(20);
            app.Property(x => x.Description).HasMaxLength(100);
            app.Property(x => x.Homepage).HasMaxLength(400);
            app.Property(x => x.DeploymentKind).HasConversion<string>().HasMaxLength(16);
            app.Property(x => x.ReviewState).HasConversion<string>().HasMaxLength(16);

            app.HasMany(x => x.RedirectUris).WithOne(x => x.App!)
                .HasForeignKey(x => x.AppId).OnDelete(DeleteBehavior.Cascade);
            app.HasMany(x => x.Scopes).WithOne(x => x.App!)
                .HasForeignKey(x => x.AppId).OnDelete(DeleteBehavior.Cascade);
            app.HasMany(x => x.Authorizations).WithOne(x => x.App!)
                .HasForeignKey(x => x.AppId).OnDelete(DeleteBehavior.Cascade);
            app.HasMany(x => x.Quotas).WithOne(x => x.App!)
                .HasForeignKey(x => x.AppId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AppRedirectUri>(uri =>
        {
            uri.Property(x => x.Uri).HasMaxLength(400);
            uri.HasIndex(x => new { x.AppId, x.Uri }).IsUnique();
        });

        modelBuilder.Entity<AppScope>(scope =>
        {
            scope.Property(x => x.Scope).HasConversion<string>().HasMaxLength(32);
            scope.HasIndex(x => new { x.AppId, x.Scope }).IsUnique();
        });

        modelBuilder.Entity<Authorization>(authorization =>
        {
            authorization.HasIndex(x => new { x.UserId, x.AppId }).IsUnique();
            authorization.Property(x => x.SubjectRef).HasMaxLength(64);
            authorization.Property(x => x.BindingLabel).HasMaxLength(64);
            authorization.HasIndex(x => new { x.AppId, x.SubjectRef }).IsUnique()
                .HasFilter("\"SubjectRef\" IS NOT NULL");

            authorization.HasMany(x => x.Scopes).WithOne(x => x.Authorization!)
                .HasForeignKey(x => x.AuthorizationId).OnDelete(DeleteBehavior.Cascade);
            authorization.HasMany(x => x.RefreshTokens).WithOne(x => x.Authorization!)
                .HasForeignKey(x => x.AuthorizationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuthorizationScope>(scope =>
        {
            scope.Property(x => x.Scope).HasConversion<string>().HasMaxLength(32);
            scope.HasIndex(x => new { x.AuthorizationId, x.Scope }).IsUnique();
        });

        modelBuilder.Entity<RefreshToken>(token =>
        {
            token.Property(x => x.TokenHash).HasMaxLength(64);
            token.HasIndex(x => x.TokenHash).IsUnique();
        });

        modelBuilder.Entity<ProviderLink>(link =>
        {
            link.Property(x => x.Provider).HasConversion<string>().HasMaxLength(16);
            link.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            link.Property(x => x.CredentialKind).HasConversion<string>().HasMaxLength(16);
            link.Property(x => x.Subject).HasMaxLength(128);
            link.Property(x => x.Version).IsConcurrencyToken();
            link.HasIndex(x => new { x.UserId, x.Provider }).IsUnique();
            link.HasIndex(x => new { x.Provider, x.Subject }).IsUnique();

            link.Property(x => x.ProtectedRefreshToken)
                .HasConversion(v => protector.Protect(v!), v => protector.Unprotect(v))
                .HasMaxLength(1024);
        });

        modelBuilder.Entity<PersonalToken>(token =>
        {
            token.Property(x => x.TokenHash).HasMaxLength(64);
            token.HasIndex(x => x.UserId).IsUnique().HasFilter("\"RevokedAt\" IS NULL");
            token.HasIndex(x => x.TokenHash).IsUnique();

            token.HasOne(x => x.User).WithMany(x => x.PersonalTokens)
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QuotaCounter>(quota =>
        {
            quota.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            quota.HasIndex(x => new { x.AppId, x.UserId, x.Kind, x.WindowStart }).IsUnique();
        });

        modelBuilder.Entity<SigningKey>(key =>
        {
            key.Property(x => x.Kid).HasMaxLength(64);
            key.HasIndex(x => x.Kid).IsUnique();
            key.Property(x => x.ProtectedPrivateKey)
                .HasConversion(v => protector.Protect(v!), v => protector.Unprotect(v));
            key.Property(x => x.PublicKey).HasMaxLength(2048);
        });

        modelBuilder.Entity<AuthorizationCode>(code =>
        {
            code.Property(x => x.CodeHash).HasMaxLength(64);
            code.HasIndex(x => x.CodeHash).IsUnique();
            code.Property(x => x.RedirectUri).HasMaxLength(400);
            code.Property(x => x.CodeChallenge).HasMaxLength(128);
            code.Property(x => x.Nonce).HasMaxLength(128);
            code.Property(x => x.Scope).HasMaxLength(200);
            code.HasOne(x => x.App).WithMany().HasForeignKey(x => x.AppId).OnDelete(DeleteBehavior.Cascade);
            code.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            code.HasOne(x => x.Authorization).WithMany().HasForeignKey(x => x.AuthorizationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeviceCode>(code =>
        {
            code.Property(x => x.DeviceCodeHash).HasMaxLength(64);
            code.HasIndex(x => x.DeviceCodeHash).IsUnique();
            code.Property(x => x.UserCode).HasMaxLength(16);
            code.HasIndex(x => x.UserCode).IsUnique();
            code.Property(x => x.Scope).HasMaxLength(200);
            code.Property(x => x.BindingLabel).HasMaxLength(64);
            code.Property(x => x.SubjectRef).HasMaxLength(64);
            code.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
            code.HasOne(x => x.App).WithMany().HasForeignKey(x => x.AppId).OnDelete(DeleteBehavior.Cascade);
            code.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            code.HasOne(x => x.Authorization).WithMany().HasForeignKey(x => x.AuthorizationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlayerProfile>(profile =>
        {
            profile.HasKey(x => x.UserId);
            profile.Property(x => x.Provider).HasConversion<string>().HasMaxLength(16);
            profile.Property(x => x.GradeRank).HasConversion<string>().HasMaxLength(32);
            profile.Property(x => x.ClassRank).HasConversion<string>().HasMaxLength(16);
            profile.Property(x => x.TitleColor).HasConversion<string>().HasMaxLength(16);
            profile.Property(x => x.Name).HasMaxLength(64);
            profile.Property(x => x.Title).HasMaxLength(128);
            profile.Property(x => x.LastError).HasMaxLength(128);
            profile.HasOne(x => x.User).WithOne(x => x.Profile)
                .HasForeignKey<PlayerProfile>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlayerRecord>(record =>
        {
            record.Property(x => x.SongType).HasConversion<string>().HasMaxLength(16);
            record.Property(x => x.Difficulty).HasConversion<string>().HasMaxLength(16);
            record.Property(x => x.ComboFlag).HasConversion<string>().HasMaxLength(32);
            record.Property(x => x.SyncFlag).HasConversion<string>().HasMaxLength(32);
            record.Property(x => x.Rank).HasConversion<string>().HasMaxLength(16);
            record.Property(x => x.Achievements).HasPrecision(9, 4);
            record.HasIndex(x => new { x.UserId, x.SongId, x.SongType, x.Difficulty }).IsUnique();
            record.HasOne(x => x.User).WithMany(x => x.Records)
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PendingBindingRow>(pending =>
        {
            pending.HasKey(x => x.Key);
            pending.Property(x => x.Key).HasMaxLength(256);
            pending.Property(x => x.Provider).HasConversion<string>().HasMaxLength(16);
            pending.Property(x => x.Payload).HasMaxLength(4096);
            pending.HasIndex(x => x.ExpiresAt);
        });
    }
}
