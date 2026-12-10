using Lemonkuma.Prober.Common;

namespace Lemonkuma.Prober.Persistence;

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? DisplayName { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<Authorization> Authorizations { get; set; } = [];
    public ICollection<ProviderLink> Links { get; set; } = [];
    public ICollection<PersonalToken> PersonalTokens { get; set; } = [];
}

public class App
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ClientId { get; set; } = "";
    public string ClientSecretHash { get; set; } = "";
    public DeploymentKind DeploymentKind { get; set; }
    public ReviewState ReviewState { get; set; } = ReviewState.Pending;
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Homepage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public ICollection<AppRedirectUri> RedirectUris { get; set; } = [];
    public ICollection<AppScope> Scopes { get; set; } = [];
    public ICollection<Authorization> Authorizations { get; set; } = [];
    public ICollection<QuotaCounter> Quotas { get; set; } = [];
}

public class AppRedirectUri
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AppId { get; set; }
    public App? App { get; set; }
    public string Uri { get; set; } = "";
}

public class AppScope
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AppId { get; set; }
    public App? App { get; set; }
    public Scope Scope { get; set; }
}

public class Authorization
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public Guid AppId { get; set; }
    public App? App { get; set; }

    /// <summary>Bumped on revoke so tokens carrying an older version stop validating.</summary>
    public int Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RevokedAt { get; set; }

    public ICollection<AuthorizationScope> Scopes { get; set; } = [];
    public ICollection<RefreshToken> RefreshTokens { get; set; } = [];
}

public class AuthorizationScope
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AuthorizationId { get; set; }
    public Authorization? Authorization { get; set; }
    public Scope Scope { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AuthorizationId { get; set; }
    public Authorization? Authorization { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public class ProviderLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public ProberType Provider { get; set; }
    public string Subject { get; set; } = "";
    public ProviderLinkState State { get; set; } = ProviderLinkState.Active;
    public string? ProtectedRefreshToken { get; set; }
    public DateTimeOffset? RefreshExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>At most one active row per user, enforced by a filtered unique index; rotation revokes the old row first.</summary>
public class PersonalToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public class QuotaCounter
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AppId { get; set; }
    public App? App { get; set; }

    /// <summary>Per-user counter; app-wide rows leave this null. Nulls don't collide in the unique index, so app-wide writes must upsert.</summary>
    public Guid? UserId { get; set; }
    public DateOnly Day { get; set; }
    public int Count { get; set; }
}
