using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>Loads and stores provider links; refresh tokens stay encrypted at rest.</summary>
public sealed class ProviderLinkStore(ProberDbContext context, SecretProtector protector, TimeProvider time)
{
    public async Task<ProviderLink?> GetActiveAsync(Guid userId, ProberType provider,
        CancellationToken cancellationToken = default)
    {
        ELink? link = await context.ProviderLinks
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Provider == provider, cancellationToken);

        return link is null || link.State == Persistence.ProviderLinkState.Revoked
            ? null
            : new ProviderLink(userId.ToString(), link.Subject, RefreshTokenOf(link));
    }

    /// <summary>The stored token lets a restarted process refresh without a fresh binding.</summary>
    private string? RefreshTokenOf(ELink link) =>
        link is { CredentialKind: CredentialKind.OAuth, ProtectedRefreshToken: { } protectedToken }
            ? protector.Unprotect(protectedToken)
            : null;

    public async Task<ELink> SaveAsync(Guid userId, ProberType provider, string subject, ProviderToken token,
        ProviderLinkState state, CancellationToken cancellationToken = default)
    {
        ELink? link = await context.ProviderLinks
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Provider == provider, cancellationToken);
        if (link is null)
        {
            link = new ELink { UserId = userId, Provider = provider, Subject = subject };
            context.ProviderLinks.Add(link);
        }
        else
        {
            link.Subject = subject;
        }

        link.State = Map(state);
        link.CredentialKind = CredentialKind.OAuth;
        link.ProtectedRefreshToken = token.RefreshToken is null ? null : protector.Protect(token.RefreshToken);
        link.RefreshExpiresAt = token.RefreshToken is null ? null : time.GetUtcNow().AddDays(30);

        await context.SaveChangesAsync(cancellationToken);
        return link;
    }

    public async Task SetRefreshedAsync(Guid userId, ProberType provider, string? protectedRefreshToken,
        CancellationToken cancellationToken = default)
    {
        if (protectedRefreshToken is null)
        {
            return;
        }

        ELink? link = await context.ProviderLinks
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Provider == provider, cancellationToken);
        if (link is not null)
        {
            link.ProtectedRefreshToken = protectedRefreshToken;
            await context.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<bool> RevokeAsync(Guid userId, ProberType provider,
        CancellationToken cancellationToken = default)
    {
        ELink? link = await context.ProviderLinks
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Provider == provider, cancellationToken);
        if (link is null)
        {
            return false;
        }

        link.State = Persistence.ProviderLinkState.Revoked;
        link.ProtectedRefreshToken = null;
        link.RefreshExpiresAt = null;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>The interface uses different state names than the row; map them one way here.</summary>
    public static Persistence.ProviderLinkState Map(ProviderLinkState state) => state switch
    {
        ProviderLinkState.Ready => Persistence.ProviderLinkState.Active,
        ProviderLinkState.NeedsBinding => Persistence.ProviderLinkState.NeedsBinding,
        ProviderLinkState.NeedsReexchange => Persistence.ProviderLinkState.NeedsReexchange,
        ProviderLinkState.NeedsPermission => Persistence.ProviderLinkState.NeedsPermission,
        ProviderLinkState.Revoked => Persistence.ProviderLinkState.Revoked,
        _ => Persistence.ProviderLinkState.NeedsBinding,
    };
}
