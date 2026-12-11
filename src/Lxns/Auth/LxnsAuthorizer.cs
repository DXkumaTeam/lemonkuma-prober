using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Lemonkuma.Prober.Lxns.Auth;

/// <summary>
/// Lxns side of ADR-0007: authorization code + PKCE, rotated refresh tokens, and ID-token checks.
/// The user approves in a browser and comes back to the caller's redirect endpoint.
/// </summary>
public sealed class LxnsAuthorizer : IProviderAuthorizer
{
    private static readonly TimeSpan ReuseWindow = TimeSpan.FromSeconds(30);

    private readonly LxnsOAuthClient _oauth;
    private readonly LxnsOAuthOptions _options;
    private readonly TimeProvider _time;
    private readonly IServiceScopeFactory? _scopes;
    private readonly ILogger<LxnsAuthorizer>? _logger;

    private readonly ConcurrentDictionary<string, ProviderToken> _tokens = new();
    private readonly ConcurrentDictionary<string, string> _refreshTokens = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _refreshLocks = new();

    public LxnsAuthorizer(LxnsOAuthClient oauth, LxnsOAuthOptions options, TimeProvider? timeProvider = null,
        IServiceScopeFactory? scopes = null, ILogger<LxnsAuthorizer>? logger = null)
    {
        _oauth = oauth;
        _options = options;
        _time = timeProvider ?? TimeProvider.System;
        _scopes = scopes;
        _logger = logger;
    }

    public ProberType Provider => ProberType.Lxns;

    public async Task<BindingStart> BeginBindingAsync(string userId, string bindingLabel,
        CancellationToken cancellationToken = default)
    {
        await _oauth.GetMetadataAsync(cancellationToken);

        string state = RandomToken();
        string verifier = RandomToken();
        string challenge = Base64Url.EncodeToString(
            SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string nonce = RandomToken();

        string url = _oauth.BuildAuthorizationUrl(state, challenge, nonce);
        return new(null, url, url, null, _time.GetUtcNow().AddMinutes(10), TimeSpan.Zero,
            null, state, verifier, nonce);
    }

    public Task<ProviderBindingState> PollBindingAsync(BindingStart binding,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ProviderBindingState.Pending);

    /// <summary>
    /// Called by the redirect handler once the browser comes back. Verifies <c>state</c>, exchanges
    /// the code, checks the ID token (signature, issuer, audience, expiry, nonce) and caches the link.
    /// </summary>
    public async Task<(string Subject, ProviderToken Token)> CompleteBindingAsync(BindingStart binding,
        string state, string code, CancellationToken cancellationToken = default)
    {
        if (binding.State is null || binding.CodeVerifier is null || binding.Nonce is null)
        {
            throw new ArgumentException("Binding was not started by this authorizer.", nameof(binding));
        }

        if (_time.GetUtcNow() > binding.ExpiresAt)
        {
            throw new LxnsOAuthException(LxnsOAuthError.InvalidGrant, "expired_binding",
                "The authorization request expired; start again.", HttpStatusCode.BadRequest);
        }

        if (!string.Equals(binding.State, state, StringComparison.Ordinal))
        {
            throw new LxnsOAuthException(LxnsOAuthError.InvalidRequest, "state_mismatch",
                "The callback state does not match the authorization request.", HttpStatusCode.BadRequest);
        }

        LxnsTokenResponse response = await _oauth.ExchangeCodeAsync(code, binding.CodeVerifier, cancellationToken);
        string subject = await ValidateIdTokenAsync(response.IdToken, binding.Nonce, cancellationToken);
        ProviderToken token = Cache(subject, response);
        return (subject, token);
    }

    public async Task<ProviderToken> GetAccessTokenAsync(ProviderLink link,
        CancellationToken cancellationToken = default)
    {
        if (TryReuse(link.Subject, out ProviderToken cached))
        {
            return cached;
        }

        SemaphoreSlim gate = _refreshLocks.GetOrAdd(link.Subject, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (TryReuse(link.Subject, out cached))
            {
                return cached;
            }

            // Prefer the newest token this process has seen; fall back to the one loaded with the link.
            string? refreshToken = _refreshTokens.TryGetValue(link.Subject, out string? remembered)
                ? remembered
                : link.RefreshToken;
            if (refreshToken is null)
            {
                throw new LxnsOAuthException(LxnsOAuthError.InvalidGrant, "invalid_grant",
                    "No refresh token for this link; authorize again.", HttpStatusCode.Unauthorized);
            }

            try
            {
                LxnsTokenResponse response = await _oauth.RefreshAsync(refreshToken, cancellationToken);
                ProviderToken token = Cache(link.Subject, response);
                if (response.RefreshToken is { } rotated)
                {
                    // Not tied to the request token: the old value is already spent upstream.
                    if (await PersistAsync(link, refreshToken, rotated) is { } winner)
                    {
                        // A racing writer may have stored something newer than ours.
                        _refreshTokens[link.Subject] = winner;
                    }
                }

                return token;
            }
            catch (LxnsOAuthException exception) when (exception.Kind == LxnsOAuthError.InvalidGrant)
            {
                _tokens.TryRemove(link.Subject, out _);
                _refreshTokens.TryRemove(link.Subject, out _);
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ProviderLinkState> ProbeAsync(ProviderLink link,
        CancellationToken cancellationToken = default)
    {
        ProviderToken token;
        try
        {
            token = await GetAccessTokenAsync(link, cancellationToken);
        }
        catch (LxnsOAuthException exception)
        {
            return exception.Kind switch
            {
                LxnsOAuthError.InvalidGrant => ProviderLinkState.NeedsBinding,
                LxnsOAuthError.InvalidClient => ProviderLinkState.NeedsReexchange,
                _ => throw exception,
            };
        }

        (HttpStatusCode status, string? message) =
            await _oauth.ProbePlayerAsync(token.AccessToken, cancellationToken);
        if (status == HttpStatusCode.Unauthorized)
        {
            Invalidate(link);
            return ProviderLinkState.NeedsReexchange;
        }

        if (status == HttpStatusCode.Forbidden &&
            message?.Contains("is disabled", StringComparison.OrdinalIgnoreCase) == true)
        {
            return ProviderLinkState.NeedsPermission;
        }

        return ProviderLinkState.Ready;
    }

    public void Invalidate(ProviderLink link) => _tokens.TryRemove(link.Subject, out _);

    /// <summary>Lxns documents no revocation endpoint; dropping the refresh token is the revoke.</summary>
    public Task RevokeAsync(ProviderLink link, CancellationToken cancellationToken = default)
    {
        Invalidate(link);
        _refreshTokens.TryRemove(link.Subject, out _);
        return Task.CompletedTask;
    }

    private async Task<string> ValidateIdTokenAsync(string? idToken, string nonce,
        CancellationToken cancellationToken)
    {
        if (idToken is null)
        {
            throw new LxnsOAuthException(LxnsOAuthError.InvalidGrant, "missing_id_token",
                "The token response carried no id_token; request the openid scope.", HttpStatusCode.BadRequest);
        }

        LxnsOAuthMetadata metadata = await _oauth.GetMetadataAsync(cancellationToken);
        JsonWebKeySet keys = new(await _oauth.GetJwksJsonAsync(cancellationToken));
        JsonWebTokenHandler handler = new();
        TokenValidationResult result = await handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = metadata.Issuer,
            ValidAudience = _options.ClientId,
            IssuerSigningKeys = keys.GetSigningKeys(),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
        });

        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
        {
            throw new LxnsOAuthException(LxnsOAuthError.InvalidGrant, "invalid_id_token",
                result.Exception?.Message ?? "The id_token failed validation.", HttpStatusCode.BadRequest);
        }

        if (!string.Equals(jwt.GetClaim("nonce")?.Value, nonce, StringComparison.Ordinal))
        {
            throw new LxnsOAuthException(LxnsOAuthError.InvalidGrant, "nonce_mismatch",
                "The id_token nonce does not match the authorization request.", HttpStatusCode.BadRequest);
        }

        string subject = jwt.Subject;
        if (string.IsNullOrEmpty(subject))
        {
            throw new LxnsOAuthException(LxnsOAuthError.InvalidGrant, "missing_subject",
                "The id_token carried no sub.", HttpStatusCode.BadRequest);
        }

        return "sub:" + subject;
    }

    private static string RandomToken() =>
        Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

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

    private ProviderToken Cache(string subject, LxnsTokenResponse response)
    {
        ProviderToken token = new(response.AccessToken, _time.GetUtcNow().AddSeconds(response.ExpiresIn),
            response.RefreshToken);
        if (response.RefreshToken is { } refreshToken)
        {
            _refreshTokens[subject] = refreshToken;
        }

        _tokens[subject] = token;
        return token;
    }

    /// <summary>Best-effort durable write; a failed save must not fail the pull that refreshed.</summary>
    private async Task<string?> PersistAsync(ProviderLink link, string previousRefreshToken, string refreshToken)
    {
        if (_scopes is null || !Guid.TryParse(link.UserId, out Guid userId))
        {
            return refreshToken;
        }

        try
        {
            await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ProviderTokenStore>()
                .SaveRefreshedAsync(userId, Provider, previousRefreshToken, refreshToken,
                    CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "Could not store the rotated Lxns refresh token for {Subject}.",
                link.Subject);
            return refreshToken;
        }
    }
}
