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
    public PlayerProfile? Profile { get; set; }
    public ICollection<PlayerRecord> Records { get; set; } = [];
}

/// <summary>
/// Latest upstream snapshot of a player's profile. One row per user; a successful sync replaces it
/// and <see cref="Provider"/> records which upstream produced it. A failed attempt keeps the old
/// values and only stamps <see cref="LastError"/> so callers can degrade instead of losing data.
/// </summary>
public class PlayerProfile
{
    public Guid UserId { get; set; }
    public User? User { get; set; }

    public ProberType Provider { get; set; }
    public string Name { get; set; } = "";
    public int DXRating { get; set; }
    public GradeRank GradeRank { get; set; }
    public ClassRank ClassRank { get; set; }
    public TitleColor TitleColor { get; set; }
    public string Title { get; set; } = "";
    public int IconId { get; set; }
    public int PlateId { get; set; }
    public int FrameId { get; set; }

    /// <summary>Null until the first successful pull.</summary>
    public DateTimeOffset? CapturedAt { get; set; }

    public DateTimeOffset? AttemptedAt { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? LastErrorAt { get; set; }
}

/// <summary>
/// One chart's best score from the latest full snapshot. <see cref="PayloadJson"/> holds the full
/// <see cref="Common.Record"/> so later endpoints can rebuild song/chart metadata without another
/// upstream call; the scalar columns exist for filtering and sorting.
/// </summary>
public class PlayerRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }

    public int SongId { get; set; }
    public ChartType SongType { get; set; }
    public Difficulty Difficulty { get; set; }

    public ComboFlag ComboFlag { get; set; }
    public SyncFlag SyncFlag { get; set; }
    public AchievementsRank Rank { get; set; }
    public decimal Achievements { get; set; }
    public int DXScore { get; set; }
    public int DXScoreRank { get; set; }
    public int DXRating { get; set; }

    public string PayloadJson { get; set; } = "";
    public DateTimeOffset CapturedAt { get; set; }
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

    /// <summary>App-scoped stable subject (<c>ref:</c>) and its display label; both optional.</summary>
    public string? SubjectRef { get; set; }
    public string? BindingLabel { get; set; }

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
    public CredentialKind CredentialKind { get; set; } = CredentialKind.OAuth;
    public ProviderLinkState State { get; set; } = ProviderLinkState.Active;

    /// <summary>Encrypted refresh token, or the encrypted personal key when <see cref="CredentialKind"/> says so.</summary>
    public string? ProtectedRefreshToken { get; set; }
    public DateTimeOffset? RefreshExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Optimistic-concurrency counter; rotated-token writes compare-and-swap on it.</summary>
    public long Version { get; set; }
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

/// <summary>Wrapped counter; the window start is the UTC day or hour, and a minute is counted once.</summary>
public class QuotaCounter
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AppId { get; set; }
    public App? App { get; set; }

    /// <summary>Per-user counter; app-wide rows leave this null. Nulls don't collide in the unique index, so app-wide writes upsert.</summary>
    public Guid? UserId { get; set; }

    public QuotaKind Kind { get; set; }
    public DateTimeOffset WindowStart { get; set; }

    /// <summary>Start of the last minute that incremented this counter; repeats inside it don't count.</summary>
    public DateTimeOffset LastMinute { get; set; }

    public int Count { get; set; }
}

/// <summary>RS256 key pair; the private half is encrypted at rest and never leaves the server.</summary>
public class SigningKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kid { get; set; } = "";
    public string ProtectedPrivateKey { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RetiredAt { get; set; }
    public DateTimeOffset? NotAfter { get; set; }
}

/// <summary>Single-use authorization code, 60 seconds, PKCE S256 bound.</summary>
public class AuthorizationCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CodeHash { get; set; } = "";
    public Guid AppId { get; set; }
    public App? App { get; set; }
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string RedirectUri { get; set; } = "";
    public string CodeChallenge { get; set; } = "";
    public string? Nonce { get; set; }

    /// <summary>Space-delimited canonical scope list.</summary>
    public string Scope { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }

    public Guid AuthorizationId { get; set; }
    public Authorization? Authorization { get; set; }

    /// <summary>Set on redemption so a replay can revoke what the first use produced.</summary>
    public Guid? IssuedRefreshTokenId { get; set; }
}

/// <summary>Device authorization grant request; polls are throttled by <see cref="Interval"/>.</summary>
public class DeviceCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string DeviceCodeHash { get; set; } = "";
    public string UserCode { get; set; } = "";
    public Guid AppId { get; set; }
    public App? App { get; set; }
    public Guid? UserId { get; set; }
    public User? User { get; set; }
    public string Scope { get; set; } = "";
    public string? BindingLabel { get; set; }
    public string? SubjectRef { get; set; }
    public DeviceCodeState State { get; set; } = DeviceCodeState.Pending;
    public int Interval { get; set; } = 5;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? LastPolledAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }

    public Guid? AuthorizationId { get; set; }
    public Authorization? Authorization { get; set; }
}

/// <summary>An in-flight upstream binding, kept in the database so a restart does not lose it.</summary>
public class PendingBindingRow
{
    /// <summary>The provider state or device code the client sends back.</summary>
    public string Key { get; set; } = "";
    public ProberType Provider { get; set; }

    /// <summary>Encrypted JSON of the pending binding.</summary>
    public string Payload { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
}
