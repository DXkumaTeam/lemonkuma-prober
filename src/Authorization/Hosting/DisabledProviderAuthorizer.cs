using Lemonkuma.Prober.Common;

namespace Lemonkuma.Prober.Authorization.Hosting;

/// <summary>Stands in for a provider whose credentials are missing, so DI always resolves.</summary>
public sealed class DisabledProviderAuthorizer(ProberType provider, string? reason) : IProviderAuthorizer
{
    public ProberType Provider => provider;

    private ProviderDisabledException Fail() => new(provider.ToString(), reason);

    public Task<BindingStart> BeginBindingAsync(string userId, string bindingLabel,
        CancellationToken cancellationToken = default) => throw Fail();

    public Task<ProviderBindingState> PollBindingAsync(BindingStart binding,
        CancellationToken cancellationToken = default) => throw Fail();

    public Task<ProviderToken> GetAccessTokenAsync(ProviderLink link,
        CancellationToken cancellationToken = default) => throw Fail();

    public Task<ProviderLinkState> ProbeAsync(ProviderLink link,
        CancellationToken cancellationToken = default) => throw Fail();

    public void Invalidate(ProviderLink link)
    {
    }

    public Task RevokeAsync(ProviderLink link, CancellationToken cancellationToken = default) => throw Fail();
}
