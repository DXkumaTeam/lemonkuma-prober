using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Creates or refreshes the per-user, per-app authorization record and its scope rows.</summary>
public sealed class GrantStore(ProberDbContext context, TimeProvider time)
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
            authorization = new() { User = user, App = app };
            context.Authorizations.Add(authorization);
        }
        else if (authorization.RevokedAt is not null)
        {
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
