using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;

namespace Lemonkuma.Prober.Authorization.Server;

public sealed record TokenResponse(string AccessToken, int ExpiresIn, string? RefreshToken, string Scope);

/// <summary>Runs the four grants; each handler authenticates its own inputs and throws <see cref="OAuthException"/>.</summary>
public sealed class TokenGrantService(
    ProberDbContext context,
    AccessTokenService tokens,
    AuthorizationCodeService codes,
    UserDirectory users,
    QuotaService quotas,
    TimeProvider time,
    IOptions<OAuthOptions> options)
{
    public const string DeviceCodeGrant = "urn:ietf:params:oauth:grant-type:device_code";
    public const string OnBehalfOfGrant = "on-behalf-of";

    /// <summary>The URN spelling some clients (and our bot contract) use for the same grant.</summary>
    public const string OnBehalfOfGrantUrn = "urn:ietf:params:oauth:grant-type:on-behalf-of";

    public async Task<TokenResponse> HandleAsync(string grantType, App app, IFormCollection form, string issuer,
        CancellationToken cancellationToken = default)
    {
        return grantType switch
        {
            "authorization_code" => await AuthorizationCodeAsync(app, form, issuer, cancellationToken),
            "refresh_token" => await RefreshTokenAsync(app, form, issuer, cancellationToken),
            DeviceCodeGrant => await DeviceCodeAsync(app, form, issuer, cancellationToken),
            OnBehalfOfGrant or OnBehalfOfGrantUrn => await OnBehalfOfAsync(app, form, issuer, cancellationToken),
            _ => throw new OAuthException(System.Net.HttpStatusCode.BadRequest,
                OAuthError.UnsupportedGrantType, $"Unsupported grant_type '{grantType}'."),
        };
    }

    private async Task<TokenResponse> AuthorizationCodeAsync(App app, IFormCollection form, string issuer,
        CancellationToken cancellationToken)
    {
        string code = form["code"].ToString();
        string redirectUri = form["redirect_uri"].ToString();
        string verifier = form["code_verifier"].ToString();
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(redirectUri) || string.IsNullOrEmpty(verifier))
        {
            throw OAuthException.InvalidRequest("code, redirect_uri and code_verifier are required.");
        }

        (AuthorizationCode row, bool replay) = await codes.RedeemAsync(code, app, redirectUri, verifier,
            cancellationToken);
        if (replay)
        {
            await codes.RevokeReplayedAsync(row, cancellationToken);
            throw OAuthException.InvalidGrant("The authorization code was already redeemed.");
        }

        PersistenceAuthorization authorization = row.Authorization!;
        IReadOnlyList<Scope> granted = ScopeWire.ParseCanonical(row.Scope);
        IReadOnlyList<Scope> scopes = Narrow(granted, form["scope"]);
        await quotas.ConsumeExchangeAsync(app, row.UserId, cancellationToken);

        (string access, string refresh, Guid refreshId) = await IssueAsync(app, authorization, scopes, row.User!,
            options.Value.AccessTokenLifetime, issuer, row.Nonce, cancellationToken);

        row.ConsumedAt = time.GetUtcNow();
        row.IssuedRefreshTokenId = refreshId;

        await context.SaveChangesAsync(cancellationToken);
        return new(access, (int)options.Value.AccessTokenLifetime.TotalSeconds, refresh,
            ScopeWire.Canonicalize(scopes));
    }

    private async Task<TokenResponse> RefreshTokenAsync(App app, IFormCollection form, string issuer,
        CancellationToken cancellationToken)
    {
        string presented = form["refresh_token"].ToString();
        if (string.IsNullOrEmpty(presented))
        {
            throw OAuthException.InvalidRequest("refresh_token is required.");
        }

        RefreshToken? row = await context.RefreshTokens
            .Include(x => x.Authorization)!.ThenInclude(x => x!.User)
            .Include(x => x.Authorization)!.ThenInclude(x => x!.Scopes)
            .SingleOrDefaultAsync(x => x.TokenHash == TokenHasher.Hash(presented), cancellationToken);

        if (row?.Authorization is null || row.Authorization.AppId != app.Id || row.Authorization.RevokedAt is not null ||
            row.RevokedAt is not null || row.ExpiresAt <= time.GetUtcNow() || row.Authorization.User is null)
        {
            throw OAuthException.InvalidGrant("The refresh token is invalid, expired or revoked.");
        }

        IReadOnlyList<Scope> granted = row.Authorization.Scopes.Select(x => x.Scope).OrderBy(x => x).ToList();
        IReadOnlyList<Scope> scopes = Narrow(granted, form["scope"]);
        await quotas.ConsumeExchangeAsync(app, row.Authorization.UserId, cancellationToken);

        (string access, string refresh, _) = await IssueAsync(app, row.Authorization, scopes, row.Authorization.User,
            options.Value.AccessTokenLifetime, issuer, null, cancellationToken);

        row.RevokedAt = time.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken);
        return new(access, (int)options.Value.AccessTokenLifetime.TotalSeconds, refresh,
            ScopeWire.Canonicalize(scopes));
    }

    private async Task<TokenResponse> DeviceCodeAsync(App app, IFormCollection form, string issuer,
        CancellationToken cancellationToken)
    {
        string deviceCode = form["device_code"].ToString();
        DeviceCode? row = await context.DeviceCodes
            .Include(x => x.Authorization)!.ThenInclude(x => x!.User)
            .SingleOrDefaultAsync(x => x.DeviceCodeHash == TokenHasher.Hash(deviceCode), cancellationToken);

        if (row is null || row.AppId != app.Id)
        {
            throw OAuthException.InvalidGrant("The device code is unknown.");
        }

        if (row.State == DeviceCodeState.Denied)
        {
            throw new OAuthException(System.Net.HttpStatusCode.BadRequest, OAuthError.AccessDenied,
                "The user denied the request.");
        }

        DateTimeOffset now = time.GetUtcNow();
        if (row.State == DeviceCodeState.Consumed || row.ExpiresAt <= now)
        {
            throw new OAuthException(System.Net.HttpStatusCode.BadRequest, OAuthError.ExpiredToken,
                "The device code expired.");
        }

        if (row.State == DeviceCodeState.Pending)
        {
            if (row.LastPolledAt is DateTimeOffset last && now - last < TimeSpan.FromSeconds(row.Interval))
            {
                row.Interval += 5;
                await context.SaveChangesAsync(cancellationToken);
                throw new OAuthException(System.Net.HttpStatusCode.BadRequest, OAuthError.SlowDown,
                    "Polling faster than the advertised interval.");
            }

            row.LastPolledAt = now;
            await context.SaveChangesAsync(cancellationToken);
            throw new OAuthException(System.Net.HttpStatusCode.BadRequest, OAuthError.AuthorizationPending,
                "The user has not decided yet.");
        }

        PersistenceAuthorization authorization = row.Authorization!;
        IReadOnlyList<Scope> scopes = ScopeWire.ParseCanonical(row.Scope);
        await quotas.ConsumeExchangeAsync(app, authorization.UserId, cancellationToken);
        (string access, string refresh, _) = await IssueAsync(app, authorization, scopes, authorization.User!,
            options.Value.AccessTokenLifetime, issuer, null, cancellationToken);

        row.State = DeviceCodeState.Consumed;
        row.ConsumedAt = now;
        await context.SaveChangesAsync(cancellationToken);
        return new(access, (int)options.Value.AccessTokenLifetime.TotalSeconds, refresh,
            ScopeWire.Canonicalize(scopes));
    }

    private async Task<TokenResponse> OnBehalfOfAsync(App app, IFormCollection form, string issuer,
        CancellationToken cancellationToken)
    {
        if (app.DeploymentKind != DeploymentKind.Confidential)
        {
            throw new OAuthException(System.Net.HttpStatusCode.BadRequest, OAuthError.UnauthorizedClient,
                "on-behalf-of is limited to confidential clients.");
        }

        string subject = form["subject"].ToString();
        if (string.IsNullOrEmpty(subject))
        {
            // The bot contract spells the key subject_ref; it carries the same value.
            subject = form["subject_ref"].ToString();
        }

        if (string.IsNullOrEmpty(subject))
        {
            throw OAuthException.InvalidRequest("subject is required.");
        }

        PersistenceAuthorization? authorization = await users.ResolveAsync(app, subject, cancellationToken);
        if (authorization is null)
        {
            // Unknown subject and unconsented user look the same on purpose.
            throw new OAuthException(System.Net.HttpStatusCode.BadRequest, OAuthError.ConsentRequired,
                "No active authorization for this subject; run the consent or device flow.");
        }

        PersistenceAuthorization loaded = await context.Authorizations
            .Include(x => x.Scopes)
            .Include(x => x.User)
            .SingleAsync(x => x.Id == authorization.Id, cancellationToken);

        IReadOnlyList<Scope> granted = loaded.Scopes.Select(x => x.Scope).OrderBy(x => x).ToList();
        IReadOnlyList<Scope> scopes = Narrow(granted, form["scope"]);
        await quotas.ConsumeExchangeAsync(app, loaded.UserId, cancellationToken);
        string access = await tokens.IssueAsync(loaded.User!, app, loaded, scopes,
            options.Value.OnBehalfOfLifetime, issuer, null, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        return new(access, (int)options.Value.OnBehalfOfLifetime.TotalSeconds, null, ScopeWire.Canonicalize(scopes));
    }

    private async Task<(string Access, string Refresh, Guid RefreshId)> IssueAsync(App app,
        PersistenceAuthorization authorization, IReadOnlyList<Scope> scopes, User user, TimeSpan lifetime, string issuer,
        string? nonce, CancellationToken cancellationToken)
    {
        string access = await tokens.IssueAsync(user, app, authorization, scopes, lifetime, issuer,
            nonce, cancellationToken);

        string refresh = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        RefreshToken row = new()
        {
            Authorization = authorization,
            TokenHash = TokenHasher.Hash(refresh),
            ExpiresAt = time.GetUtcNow() + options.Value.RefreshTokenLifetime,
        };
        context.RefreshTokens.Add(row);

        return (access, refresh, row.Id);
    }

    private static IReadOnlyList<Scope> Narrow(IReadOnlyList<Scope> granted, string? requested)
    {
        IReadOnlyList<Scope> wanted = ScopeWire.ParseRequested(requested);
        if (wanted.Count == 0)
        {
            return granted;
        }

        if (wanted.Any(x => !granted.Contains(x)))
        {
            throw OAuthException.InvalidScope("The requested scope exceeds the granted scope.");
        }

        return wanted.OrderBy(x => x).ToList();
    }
}
