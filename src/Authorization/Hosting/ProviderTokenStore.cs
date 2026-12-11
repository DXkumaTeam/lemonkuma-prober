using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>
/// Writes a rotated refresh token back to the link. A compare-and-swap keeps a slower refresh from
/// overwriting a newer token another scope already stored.
/// </summary>
public sealed class ProviderTokenStore(ProberDbContext context, SecretProtector protector)
{
    public async Task SaveRefreshedAsync(Guid userId, ProberType provider, string? previousRefreshToken,
        string refreshToken, CancellationToken cancellationToken = default)
    {
        ELink? link = await context.ProviderLinks
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Provider == provider, cancellationToken);
        if (link is null || link.CredentialKind != CredentialKind.OAuth)
        {
            return;
        }

        if (link.ProtectedRefreshToken is { } stored)
        {
            string current = protector.Unprotect(stored);
            if (previousRefreshToken is not null &&
                !string.Equals(current, previousRefreshToken, StringComparison.Ordinal))
            {
                // Someone already stored a token newer than the one this refresh consumed.
                return;
            }
        }

        link.ProtectedRefreshToken = protector.Protect(refreshToken);
        await context.SaveChangesAsync(cancellationToken);
    }
}
