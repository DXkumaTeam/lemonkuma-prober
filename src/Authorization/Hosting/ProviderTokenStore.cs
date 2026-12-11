using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>
/// Writes a rotated refresh token back to the link. A compare-and-swap keeps a slower refresh from
/// overwriting a newer token another scope already stored; the stored winner is returned.
/// </summary>
public sealed class ProviderTokenStore(ProberDbContext context, SecretProtector protector)
{
    public async Task<string?> SaveRefreshedAsync(Guid userId, ProberType provider,
        string? previousRefreshToken, string refreshToken, CancellationToken cancellationToken = default)
    {
        ELink? link = await context.ProviderLinks
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Provider == provider, cancellationToken);
        if (link is null || link.CredentialKind != CredentialKind.OAuth)
        {
            return null;
        }

        if (!Matches(link, previousRefreshToken))
        {
            return RefreshTokenOf(link);
        }

        Apply(link, refreshToken);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return refreshToken;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another writer got there first; keep theirs unless it is older than ours.
            await context.Entry(link).ReloadAsync(cancellationToken);
            if (!Matches(link, previousRefreshToken))
            {
                return RefreshTokenOf(link);
            }

            Apply(link, refreshToken);
            await context.SaveChangesAsync(cancellationToken);
            return refreshToken;
        }
    }

    private void Apply(ELink link, string refreshToken)
    {
        link.ProtectedRefreshToken = protector.Protect(refreshToken);
        link.Version++;
    }

    private bool Matches(ELink link, string? previousRefreshToken) =>
        previousRefreshToken is null ||
        string.Equals(RefreshTokenOf(link), previousRefreshToken, StringComparison.Ordinal);

    private string? RefreshTokenOf(ELink link) =>
        link.ProtectedRefreshToken is { } stored ? protector.Unprotect(stored) : null;
}
