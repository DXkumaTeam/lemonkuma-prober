using System.Net;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Creates or refreshes the per-user, per-app authorization record and its scope rows.</summary>
public sealed class GrantStore(ProberDbContext context, TimeProvider time, IOptions<OAuthOptions> options)
{
    public async Task<PersistenceAuthorization> UpsertAsync(User user, App app, IReadOnlyList<Scope> scopes,
        string? subjectRef = null, string? bindingLabel = null,
        CancellationToken cancellationToken = default)
    {
        PersistenceAuthorization? authorization = await context.Authorizations
            .Include(x => x.Scopes)
            .SingleOrDefaultAsync(x => x.UserId == user.Id && x.AppId == app.Id, cancellationToken);

        if (authorization is null)
        {
            await EnsureRoomForUnreviewedAsync(app, cancellationToken);
            authorization = new() { User = user, App = app };
            context.Authorizations.Add(authorization);
        }
        else if (authorization.RevokedAt is not null)
        {
            // Re-consent is a new grant and must respect the same allowance.
            await EnsureRoomForUnreviewedAsync(app, cancellationToken);
            authorization.RevokedAt = null;
            authorization.Version++;
        }

        if (subjectRef is not null)
        {
            authorization.SubjectRef = subjectRef;
        }

        if (bindingLabel is not null)
        {
            authorization.BindingLabel = bindingLabel;
        }

        foreach (AuthorizationScope existing in authorization.Scopes.Where(x => !scopes.Contains(x.Scope)).ToList())
        {
            authorization.Scopes.Remove(existing);
        }

        HashSet<Scope> present = authorization.Scopes.Select(x => x.Scope).ToHashSet();
        foreach (Scope scope in scopes.Where(x => !present.Contains(x)))
        {
            // Explicit Add: a scope discovered only through the navigation can be attached as Modified.
            context.Add(new AuthorizationScope { Authorization = authorization, Scope = scope });
        }

        await context.SaveChangesAsync(cancellationToken);
        return authorization;
    }

    /// <summary>
    /// The ADR-0006 allowance on apps that are not approved yet. The count-then-insert can race by one
    /// user under concurrent approvals, which the allowance tolerates.
    /// </summary>
    private async Task EnsureRoomForUnreviewedAsync(App app, CancellationToken cancellationToken)
    {
        if (app.ReviewState == ReviewState.Approved)
        {
            return;
        }

        int cap = options.Value.UnreviewedAuthorizedUserCap;
        int authorized = await context.Authorizations
            .CountAsync(x => x.AppId == app.Id && x.RevokedAt == null, cancellationToken);
        if (authorized >= cap)
        {
            throw new OAuthException(HttpStatusCode.Forbidden, OAuthError.AccessDenied,
                $"The app is not approved yet and has reached its limit of {cap} authorized users.");
        }
    }

    /// <summary>Bumps the version so every token minted under the authorization stops validating.</summary>
    public async Task RevokeAsync(PersistenceAuthorization authorization, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = time.GetUtcNow();
        authorization.RevokedAt ??= now;
        authorization.Version++;

        List<RefreshToken> live = await context.RefreshTokens
            .Where(x => x.AuthorizationId == authorization.Id && x.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (RefreshToken token in live)
        {
            token.RevokedAt = now;
        }

        await context.SaveChangesAsync(cancellationToken);
    }
}
