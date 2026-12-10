using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;

namespace Lemonkuma.Prober.Authorization.Server;

public enum AccessKind
{
    OAuth,
    PersonalToken,
}

public sealed record AccessTokenInfo(User User, App? App, PersistenceAuthorization? Authorization,
    IReadOnlyList<Scope> Scopes, AccessKind Kind);

/// <summary>Issues and validates the short-lived RS256 access tokens.</summary>
public sealed class AccessTokenService(
    ProberDbContext context,
    SigningKeyService keys,
    TimeProvider time)
{
    private static readonly JsonWebTokenHandler Handler = new();

    public async Task<string> IssueAsync(User user, App app, PersistenceAuthorization authorization,
        IReadOnlyList<Scope> scopes, TimeSpan lifetime, string issuer, string? nonce = null,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = time.GetUtcNow();
        (string _, SigningCredentials credentials) = await keys.GetSigningAsync(cancellationToken);

        List<Claim> claims =
        [
            new("sub", user.Id.ToString()),
            new("client_id", app.ClientId),
            new("scope", ScopeWire.Canonicalize(scopes)),
            new("auth", authorization.Id.ToString()),
            new("ver", authorization.Version.ToString()),
            new("jti", Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(12))),
        ];
        if (!string.IsNullOrEmpty(nonce))
        {
            claims.Add(new("nonce", nonce));
        }

        if (!string.IsNullOrEmpty(authorization.BindingLabel))
        {
            claims.Add(new("binding_label", authorization.BindingLabel));
        }

        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = issuer,
            Audience = issuer,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.UtcDateTime + lifetime,
            SigningCredentials = credentials,
        };

        string token = Handler.CreateToken(descriptor);
        return token;
    }

    /// <summary>Validates signature, lifetime, issuer and the authorization version; null when invalid.</summary>
    public async Task<AccessTokenInfo?> ValidateAsync(string token, string issuer,
        CancellationToken cancellationToken = default)
    {
        JsonWebKeySet jwks = new(await keys.GetJwksJsonAsync(cancellationToken));
        TokenValidationResult result = await Handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudience = issuer,
            IssuerSigningKeys = jwks.GetSigningKeys(),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            // Validate against the injected clock, not the process clock.
            LifetimeValidator = (notBefore, expires, _, parameters) =>
            {
                DateTimeOffset now = time.GetUtcNow();
                return (notBefore is null || notBefore <= now.UtcDateTime + parameters.ClockSkew) &&
                    (expires is null || expires >= now.UtcDateTime - parameters.ClockSkew);
            },
        });

        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
        {
            return null;
        }

        if (!Guid.TryParse(jwt.GetClaim("auth")?.Value, out Guid authorizationId) ||
            !Guid.TryParse(jwt.Subject, out Guid userId) ||
            !int.TryParse(jwt.GetClaim("ver")?.Value, out int version) ||
            jwt.GetClaim("client_id")?.Value is not string clientId)
        {
            return null;
        }

        PersistenceAuthorization? authorization = await context.Authorizations
            .Include(x => x.User)
            .Include(x => x.App)
            .Include(x => x.Scopes)
            .SingleOrDefaultAsync(x => x.Id == authorizationId, cancellationToken);

        if (authorization is null || authorization.RevokedAt is not null || authorization.Version != version ||
            authorization.User is null || authorization.App is null ||
            authorization.UserId != userId || authorization.App.ClientId != clientId)
        {
            return null;
        }

        IReadOnlyList<Scope> scopes = ScopeWire.ParseRequested(jwt.GetClaim("scope")?.Value);
        return new AccessTokenInfo(authorization.User, authorization.App, authorization, scopes, AccessKind.OAuth);
    }

    /// <summary>Parses claims without validating; used by revocation with a signature check done separately.</summary>
    public static JsonWebToken? Read(string token) =>
        Handler.CanReadToken(token) ? Handler.ReadJsonWebToken(token) : null;

    public static string SerializeError(string error, string description) =>
        JsonSerializer.Serialize(new { error, error_description = description });
}
