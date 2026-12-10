using PersistenceUser = Lemonkuma.Prober.Persistence.User;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class PersistenceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SecretProtector _protector;

    public PersistenceTests()
    {
        _connection = new("DataSource=:memory:");
        _connection.Open();
        _protector = new(new EphemeralDataProtectionProvider());
        using ProberDbContext context = CreateContext();
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private ProberDbContext CreateContext()
    {
        DbContextOptions<ProberDbContext> options = new DbContextOptionsBuilder<ProberDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new(options, _protector);
    }

    private static (PersistenceUser User, App App) SeedActors(ProberDbContext context)
    {
        PersistenceUser user = new() { DisplayName = "u" };
        App app = new() { ClientId = "client", ClientSecretHash = "hash", Name = "app" };
        context.Add(user);
        context.Add(app);
        context.SaveChanges();
        return (user, app);
    }

    private static PersistenceAuthorization NewAuthorization(ProberDbContext context, PersistenceUser user, App app)
    {
        PersistenceAuthorization authorization = new() { User = user, App = app };
        context.Add(authorization);
        return authorization;
    }

    [Fact]
    public void ModelHasMigrations()
    {
        using ProberDbContext context = CreateContext();
        Assert.NotEmpty(context.Database.GetMigrations());
    }

    [Fact]
    public void SqliteMigrationsApplyAndRollBack()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lemonkuma-{Guid.NewGuid():N}.db");
        DbContextOptions<ProberDbContext> options = new DbContextOptionsBuilder<ProberDbContext>()
            .UseSqlite($"DataSource={path}")
            .ConfigureWarnings(x => x.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;
        try
        {
            using (ProberDbContext context = new(options, _protector))
            {
                context.Database.Migrate();
                Assert.Equal(1, context.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type='table' AND name='Users'")
                    .Single());

                context.GetService<IMigrator>().Migrate("0");
                Assert.Empty(context.Database.GetAppliedMigrations());
                Assert.Equal(0, context.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM sqlite_master WHERE type='table' AND name='Users'")
                    .Single());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public void PostgresMigrationsApplyAndRollBack()
    {
        string? connectionString = Environment.GetEnvironmentVariable("LEMONKUMA_TEST_POSTGRES");
        if (string.IsNullOrEmpty(connectionString))
        {
            return;
        }

        DbContextOptions<ProberDbContext> options = new DbContextOptionsBuilder<ProberDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        using ProberDbContext context = new(options, _protector);
        context.Database.Migrate();

        PersistenceUser user = new() { DisplayName = "smoke" };
        context.Add(user);
        context.SaveChanges();

        using (ProberDbContext read = new(options, _protector))
        {
            Assert.NotNull(read.Users.SingleOrDefault(x => x.Id == user.Id));
        }

        context.GetService<IMigrator>().Migrate("0");
        Assert.Empty(context.Database.GetAppliedMigrations());
    }

    [Fact]
    public void DuplicateAuthorizationForSameUserAndAppIsRejected()
    {
        using ProberDbContext context = CreateContext();
        (PersistenceUser user, App app) = SeedActors(context);
        NewAuthorization(context, user, app);
        NewAuthorization(context, user, app);

        Assert.Throws<DbUpdateException>(() => context.SaveChanges());
    }

    [Fact]
    public void DuplicateLinkForSameUserAndProviderIsRejected()
    {
        using ProberDbContext context = CreateContext();
        (PersistenceUser user, _) = SeedActors(context);
        context.Add(new ProviderLink { User = user, Provider = ProberType.Lxns, Subject = "sub:1" });
        context.Add(new ProviderLink { User = user, Provider = ProberType.Lxns, Subject = "sub:2" });

        Assert.Throws<DbUpdateException>(() => context.SaveChanges());
    }

    [Fact]
    public void SecondPersonalTokenIsRejected()
    {
        using ProberDbContext context = CreateContext();
        (PersistenceUser user, _) = SeedActors(context);
        context.Add(new PersonalToken { User = user, TokenHash = "a", ExpiresAt = DateTimeOffset.UtcNow });
        context.Add(new PersonalToken { User = user, TokenHash = "b", ExpiresAt = DateTimeOffset.UtcNow });

        Assert.Throws<DbUpdateException>(() => context.SaveChanges());
    }

    [Fact]
    public void RevokingOldPersonalTokenFreesTheSlot()
    {
        using (ProberDbContext context = CreateContext())
        {
            (PersistenceUser user, _) = SeedActors(context);
            context.Add(new PersonalToken { User = user, TokenHash = "old", ExpiresAt = DateTimeOffset.UtcNow });
            context.SaveChanges();
        }

        using (ProberDbContext context = CreateContext())
        {
            PersonalToken old = context.PersonalTokens.Single();
            old.RevokedAt = DateTimeOffset.UtcNow;
            context.Add(new PersonalToken { UserId = old.UserId, TokenHash = "new", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) });
            context.SaveChanges();
        }

        using (ProberDbContext context = CreateContext())
        {
            Assert.Equal(2, context.PersonalTokens.Count());
            Assert.Equal("new", context.PersonalTokens.Single(x => x.RevokedAt == null).TokenHash);
        }
    }

    [Fact]
    public void AppWideQuotaCountersUseNullUserId()
    {
        using ProberDbContext context = CreateContext();
        (PersistenceUser user, App app) = SeedActors(context);
        DateTimeOffset day = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset minute = day.AddMinutes(1);
        context.Add(new QuotaCounter { App = app, UserId = user.Id, Kind = QuotaKind.DataUser, WindowStart = day, LastMinute = minute, Count = 1 });
        context.Add(new QuotaCounter { App = app, UserId = null, Kind = QuotaKind.DataApp, WindowStart = day, LastMinute = minute, Count = 1 });
        context.Add(new QuotaCounter { App = app, UserId = null, Kind = QuotaKind.DataApp, WindowStart = day, LastMinute = minute, Count = 1 });
        context.SaveChanges();
        Assert.Equal(3, context.QuotaCounters.Count());
    }

    [Fact]
    public void DeletingAppCascadesToAuthorizationsAndRefreshTokens()
    {
        using (ProberDbContext context = CreateContext())
        {
            (PersistenceUser user, App app) = SeedActors(context);
            PersistenceAuthorization authorization = NewAuthorization(context, user, app);
            context.Add(new RefreshToken { Authorization = authorization, TokenHash = "t", ExpiresAt = DateTimeOffset.UtcNow });
            context.SaveChanges();
        }

        using (ProberDbContext context = CreateContext())
        {
            context.Apps.Remove(context.Apps.Single());
            context.SaveChanges();
        }

        using (ProberDbContext context = CreateContext())
        {
            Assert.Empty(context.Authorizations);
            Assert.Empty(context.RefreshTokens);
        }
    }

    [Fact]
    public void DeleteAuthorizationCascadesToRefreshTokens()
    {
        using (ProberDbContext context = CreateContext())
        {
            (PersistenceUser user, App app) = SeedActors(context);
            PersistenceAuthorization authorization = NewAuthorization(context, user, app);
            context.Add(new RefreshToken { Authorization = authorization, TokenHash = "t", ExpiresAt = DateTimeOffset.UtcNow });
            context.SaveChanges();
        }

        using (ProberDbContext context = CreateContext())
        {
            context.Authorizations.Remove(context.Authorizations.Single());
            context.SaveChanges();
        }

        using (ProberDbContext context = CreateContext())
        {
            Assert.Empty(context.RefreshTokens);
        }
    }

    [Fact]
    public void RefreshTokenIsStoredEncryptedAndReadsBack()
    {
        Guid linkId;
        using (ProberDbContext context = CreateContext())
        {
            (PersistenceUser user, _) = SeedActors(context);
            ProviderLink link = new()
            {
                User = user,
                Provider = ProberType.Lxns,
                Subject = "sub:1",
                ProtectedRefreshToken = "plain-refresh-token",
            };
            context.Add(link);
            context.SaveChanges();
            linkId = link.Id;
        }

        using (ProberDbContext context = CreateContext())
        {
            string stored = context.Database
                .SqlQuery<string>($"SELECT \"ProtectedRefreshToken\" AS \"Value\" FROM \"ProviderLinks\"")
                .Single();
            Assert.NotEqual("plain-refresh-token", stored);
            Assert.Equal("plain-refresh-token", context.ProviderLinks.Single(x => x.Id == linkId).ProtectedRefreshToken);
        }
    }

    [Fact]
    public void DuplicateQuotaCounterIsRejected()
    {
        using ProberDbContext context = CreateContext();
        (PersistenceUser user, App app) = SeedActors(context);
        DateTimeOffset day = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset minute = day.AddMinutes(1);
        context.Add(new QuotaCounter { App = app, UserId = user.Id, Kind = QuotaKind.DataUser, WindowStart = day, LastMinute = minute, Count = 1 });
        context.Add(new QuotaCounter { App = app, UserId = user.Id, Kind = QuotaKind.DataUser, WindowStart = day, LastMinute = minute, Count = 2 });

        Assert.Throws<DbUpdateException>(() => context.SaveChanges());
    }
}
