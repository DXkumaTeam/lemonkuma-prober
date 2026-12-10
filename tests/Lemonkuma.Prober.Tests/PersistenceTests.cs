using PersistenceUser = Lemonkuma.Prober.Persistence.User;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
    public void RotatingPersonalTokenReplacesTheStoredRow()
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
            context.PersonalTokens.Remove(old);
            context.Add(new PersonalToken { UserId = old.UserId, TokenHash = "new", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) });
            context.SaveChanges();
        }

        using (ProberDbContext context = CreateContext())
        {
            Assert.Equal("new", context.PersonalTokens.Single().TokenHash);
        }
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
        DateOnly day = new(2026, 12, 10);
        context.Add(new QuotaCounter { App = app, UserId = user.Id, Day = day, Count = 1 });
        context.Add(new QuotaCounter { App = app, UserId = user.Id, Day = day, Count = 2 });

        Assert.Throws<DbUpdateException>(() => context.SaveChanges());
    }
}
