using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.DivingFish;

/// <summary>Builds DivingFish clients with the shared 3s timeout; tests inject a transport.</summary>
public sealed class DfClientFactory(IOptions<ProvidersOptions> options, UpstreamTransport transport = default)
{
    private TimeSpan Timeout => transport.Timeout ?? UpstreamRequestPolicy.Timeout(options.Value.RequestTimeoutSeconds);

    public DfResourceClient CreateResource() => new(transport.WithDefaultTimeout(Timeout));

    public DfPersonalClient CreatePersonal(string importToken) => new(importToken, transport.WithDefaultTimeout(Timeout));
}
