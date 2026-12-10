using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Common;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Lemonkuma.Prober.DivingFish.Auth;

/// <summary>
/// DivingFish side of ADR-0007: device-code binding plus on-behalf-of exchange, with the five-minute
/// token cached per subject. Consent failures are states, not exceptions.
/// </summary>
public sealed class DivingFishAuthorizer : IProviderAuthorizer
{
    private static readonly TimeSpan ReuseWindow = TimeSpan.FromSeconds(30);

    private readonly DfOAuthClient _oauth;
    private readonly string _clientId;
    private readonly TimeProvider _time;

    private readonly ConcurrentDictionary<string, ProviderToken> _tokens = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _exchangeLocks = new();

    public DivingFishAuthorizer(DfOAuthClient oauth, string clientId, TimeProvider? timeProvider = null)
    {
        _oauth = oauth;
        _clientId = clientId;
        _time = timeProvider ?? TimeProvider.System;
    }

    public ProberType Provider => ProberType.DivingFish;

    /// <summary>The provider-side key for a Lemonkuma user; stable per client, so ids don't leak.</summary>
    public string CreateSubject(string userId) =>
        "ref:" + Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{_clientId}:{userId}")));

    public async Task<BindingStart> BeginBindingAsync(string userId, string bindingLabel,
        CancellationToken cancellationToken = default)
    {
        string subject = CreateSubject(userId);
        DfDeviceAuthorization device =
            await _oauth.StartDeviceAuthorizationAsync(subject, bindingLabel, cancellationToken);
        return new(device.DeviceCode, device.VerificationUri, device.VerificationUriComplete, device.UserCode,
            _time.GetUtcNow().AddSeconds(device.ExpiresIn), TimeSpan.FromSeconds(device.Interval), subject);
    }

    public async Task<ProviderBindingState> PollBindingAsync(BindingStart binding,
        CancellationToken cancellationToken = default)
    {
        if (binding.DeviceCode is null)
        {
            throw new ArgumentException("Binding has no device code.", nameof(binding));
        }

        try
        {
            DfTokenResponse token = await _oauth.PollDeviceTokenAsync(binding.DeviceCode, cancellationToken);
            Cache(SubjectOf(binding), token);
            return ProviderBindingState.Completed;
        }
        catch (DfOAuthException exception)
        {
            return exception.Kind switch
            {
                DfOAuthError.AuthorizationPending or DfOAuthError.SlowDown => ProviderBindingState.Pending,
                DfOAuthError.AccessDenied => ProviderBindingState.Denied,
                DfOAuthError.ExpiredToken => ProviderBindingState.Expired,
                _ => throw exception,
            };
        }
    }

    public async Task<ProviderToken> GetAccessTokenAsync(ProviderLink link,
        CancellationToken cancellationToken = default)
    {
        if (TryReuse(link.Subject, out ProviderToken cached))
        {
            return cached;
        }

        SemaphoreSlim gate = _exchangeLocks.GetOrAdd(link.Subject, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (TryReuse(link.Subject, out cached))
            {
                return cached;
            }

            DfTokenResponse token = await _oauth.ExchangeOnBehalfOfAsync(link.Subject, null, cancellationToken);
            return Cache(link.Subject, token);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ProviderLinkState> ProbeAsync(ProviderLink link,
        CancellationToken cancellationToken = default)
    {
        if (TryReuse(link.Subject, out _))
        {
            return ProviderLinkState.Ready;
        }

        try
        {
            await GetAccessTokenAsync(link, cancellationToken);
            return ProviderLinkState.Ready;
        }
        catch (DfOAuthException exception)
        {
            return exception.Kind switch
            {
                DfOAuthError.ConsentRequired => ProviderLinkState.NeedsBinding,
                DfOAuthError.InvalidClient or DfOAuthError.InvalidScope or DfOAuthError.UnauthorizedClient =>
                    ProviderLinkState.NeedsReexchange,
                _ => throw exception,
            };
        }
    }

    public void Invalidate(ProviderLink link) => _tokens.TryRemove(link.Subject, out _);

    public async Task RevokeAsync(ProviderLink link, CancellationToken cancellationToken = default)
    {
        if (_tokens.TryRemove(link.Subject, out ProviderToken token))
        {
            await _oauth.RevokeAsync(token.AccessToken, "access_token", cancellationToken);
        }
    }

    private static string SubjectOf(BindingStart binding) =>
        binding.Subject ?? throw new ArgumentException("Binding has no subject.", nameof(binding));

    private bool TryReuse(string subject, out ProviderToken token)
    {
        if (_tokens.TryGetValue(subject, out ProviderToken? cached) &&
            cached.ExpiresAt - ReuseWindow > _time.GetUtcNow())
        {
            token = cached;
            return true;
        }

        token = null!;
        return false;
    }

    private ProviderToken Cache(string subject, DfTokenResponse response)
    {
        ProviderToken token = new(response.AccessToken, _time.GetUtcNow().AddSeconds(response.ExpiresIn),
            response.RefreshToken);
        _tokens[subject] = token;
        return token;
    }
}
