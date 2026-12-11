using Lemonkuma.Prober.Persistence;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>Builds the authorizer identity from a stored link, decrypting through its protector.</summary>
public sealed class ProviderLinkIdentity(SecretProtector protector)
{
    /// <summary>An OAuth row carries its decrypted refresh token so a cold process can refresh.</summary>
    public ProviderLink From(ELink link) =>
        new(link.UserId.ToString(), link.Subject, RefreshTokenOf(link));

    public string? RefreshTokenOf(ELink link) =>
        link is { CredentialKind: CredentialKind.OAuth, ProtectedRefreshToken: { } stored }
            ? protector.Unprotect(stored)
            : null;
}
