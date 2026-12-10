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
            link.Property(x => x.Subject).HasMaxLength(128);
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
            quota.HasIndex(x => new { x.AppId, x.UserId, x.Day }).IsUnique();
        });
    }
}
