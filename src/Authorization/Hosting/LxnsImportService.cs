using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;

namespace Lemonkuma.Prober.Authorization.Hosting;

public sealed record LxnsImportOutcome(bool Imported, string Reason, string Subject,
    Persistence.ProviderLinkState State);

/// <summary>
/// One-off migration from bot-held Lxns personal keys. The key is verified first, then stored
/// encrypted; a live OAuth link always wins so a later re-import cannot downgrade it.
/// </summary>
public sealed class LxnsImportService(ProberDbContext context, SecretProtector protector, ILxnsKeyProbe probe)
{
    public async Task<LxnsImportOutcome> ImportAsync(Guid userId, string personalToken,
        CancellationToken cancellationToken = default)
    {
        Lxns.Models.Player player = await probe.VerifyAsync(personalToken, cancellationToken);
        string subject = "key:" + player.FriendCode;

        ELink? link = await context.ProviderLinks
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Provider == ProberType.Lxns, cancellationToken);
        if (link is { State: not Persistence.ProviderLinkState.Revoked } &&
            link.CredentialKind == CredentialKind.OAuth)
        {
            return new(false, "oauth_link_exists", link.Subject, link.State);
        }

        if (link is null)
        {
            link = new ELink { UserId = userId, Provider = ProberType.Lxns };
            context.ProviderLinks.Add(link);
        }

        link.Subject = subject;
        link.CredentialKind = CredentialKind.PersonalKey;
        link.State = Persistence.ProviderLinkState.Active;
        link.ProtectedRefreshToken = protector.Protect(personalToken);
        link.RefreshExpiresAt = null;

        await context.SaveChangesAsync(cancellationToken);
        return new(true, "imported", subject, Persistence.ProviderLinkState.Active);
    }
}
