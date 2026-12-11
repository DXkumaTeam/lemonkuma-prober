using Lemonkuma.Prober.Persistence;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>Builds the authorizer identity from a stored link.</summary>
public static class ProviderLinkIdentity
{
    /// <summary>An OAuth row carries its decrypted refresh token so a cold process can refresh.</summary>
    public static ProviderLink From(ELink link, SecretProtector protector) =>
        new(link.UserId.ToString(), link.Subject, RefreshTokenOf(link, protector));

    public static string? RefreshTokenOf(ELink link, SecretProtector protector) =>
        link is { CredentialKind: CredentialKind.OAuth, ProtectedRefreshToken: { } stored }
            ? protector.Unprotect(stored)
            : null;
}
