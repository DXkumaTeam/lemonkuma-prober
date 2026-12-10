using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;
using System.Text;

namespace Lemonkuma.Prober.Authorization.Server;

public sealed class AuthorizationCodeService(
    ProberDbContext context,
    TimeProvider time,
    IOptions<OAuthOptions> options)
{
    public async Task<string> IssueAsync(App app, User user, PersistenceAuthorization authorization, string redirectUri,
        string codeChallenge, string? nonce, IReadOnlyList<Scope> scopes,
        CancellationToken cancellationToken = default)
    {
        string code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        context.AuthorizationCodes.Add(new AuthorizationCode
        {
            CodeHash = TokenHasher.Hash(code),
            App = app,
            User = user,
            Authorization = authorization,
            RedirectUri = redirectUri,
            CodeChallenge = codeChallenge,
            Nonce = nonce,
            Scope = ScopeWire.Canonicalize(scopes),
            ExpiresAt = time.GetUtcNow() + options.Value.CodeLifetime,
        });
        await context.SaveChangesAsync(cancellationToken);
        return code;
    }

    /// <summary>Checks everything except consumption; a consumed code is reported as a replay.</summary>
    public async Task<(AuthorizationCode Code, bool Replay)> RedeemAsync(string code, App app, string redirectUri,
        string codeVerifier, CancellationToken cancellationToken = default)
    {
        AuthorizationCode? row = await context.AuthorizationCodes
            .Include(x => x.Authorization)
            .Include(x => x.User)
            .SingleOrDefaultAsync(x => x.CodeHash == TokenHasher.Hash(code), cancellationToken)
            ?? throw OAuthException.InvalidGrant("The authorization code is unknown.");

        if (row.AppId != app.Id)
        {
            throw OAuthException.InvalidGrant("The authorization code belongs to another client.");
        }

        if (row.RedirectUri != redirectUri)
        {
            throw OAuthException.InvalidGrant("The redirect_uri does not match the authorization request.");
        }

        if (row.ExpiresAt <= time.GetUtcNow())
        {
            throw OAuthException.InvalidGrant("The authorization code expired.");
        }

        string expected = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(codeVerifier)));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected),
                Encoding.UTF8.GetBytes(row.CodeChallenge)))
        {
            throw OAuthException.InvalidGrant("The PKCE verifier does not match the challenge.");
        }

        return (row, row.ConsumedAt is not null);
    }

    /// <summary>Replay response: kill what the first redemption produced and invalidate the grant's tokens.</summary>
    public async Task RevokeReplayedAsync(AuthorizationCode code, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (code.IssuedRefreshTokenId is Guid refreshId)
        {
            RefreshToken? refresh = await context.RefreshTokens
                .SingleOrDefaultAsync(x => x.Id == refreshId, cancellationToken);
            if (refresh is not null)
            {
                refresh.RevokedAt ??= now;
            }
        }

        if (code.Authorization is not null)
        {
            code.Authorization.RevokedAt ??= now;
            code.Authorization.Version++;
        }

        await context.SaveChangesAsync(cancellationToken);
    }
}
