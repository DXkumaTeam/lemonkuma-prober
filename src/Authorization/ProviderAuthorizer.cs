using Lemonkuma.Prober.Common;

namespace Lemonkuma.Prober.Authorization;

public enum ProviderBindingState
{
    Pending,
    Completed,
    Expired,
    Denied,
}

public enum ProviderLinkState
{
    Ready,
    NeedsBinding,
    NeedsReexchange,
    NeedsPermission,
    Revoked,
}

/// <summary>
/// Handed to the consumer so it can show the user where to approve. DivingFish uses a device code;
/// providers with a plain redirect flow may only fill the URI fields. Redirect flows return the
/// state/verifier/nonce the caller must keep until the callback.
/// </summary>
public sealed record BindingStart(
    string? DeviceCode,
    string VerificationUri,
    string? VerificationUriComplete,
    string? UserCode,
    DateTimeOffset ExpiresAt,
    TimeSpan Interval,
    string? Subject = null,
    string? State = null,
    string? CodeVerifier = null,
    string? Nonce = null);

public sealed record ProviderToken(string AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken = null);

/// <summary>
/// A user's relationship with one upstream; <see cref="Subject"/> is the provider-side key and
/// <see cref="RefreshToken"/> is the decrypted stored token, if the caller loaded one.
/// </summary>
public sealed record ProviderLink(string UserId, string Subject, string? RefreshToken = null);

/// <summary>
/// One implementation per upstream (ADR-0007). Implementations cache tokens themselves and keep
/// every failure mode as a state rather than guessing at call sites.
/// </summary>
public interface IProviderAuthorizer
{
    ProberType Provider { get; }

    Task<BindingStart> BeginBindingAsync(string userId, string bindingLabel,
        CancellationToken cancellationToken = default);

    Task<ProviderBindingState> PollBindingAsync(BindingStart binding, CancellationToken cancellationToken = default);

    Task<ProviderToken> GetAccessTokenAsync(ProviderLink link, CancellationToken cancellationToken = default);

    Task<ProviderLinkState> ProbeAsync(ProviderLink link, CancellationToken cancellationToken = default);

    /// <summary>Drops a cached token without calling the provider — use after a 401.</summary>
    void Invalidate(ProviderLink link);

    Task RevokeAsync(ProviderLink link, CancellationToken cancellationToken = default);
}
