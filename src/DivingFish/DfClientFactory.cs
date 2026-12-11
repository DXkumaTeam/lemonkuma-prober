using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.DivingFish;

/// <summary>Builds DivingFish clients with the shared 3s timeout; tests inject a handler.</summary>
public sealed class DfClientFactory(IOptions<ProvidersOptions> options, HttpMessageHandler? handler = null,
    TimeSpan? timeout = null)
{
    private TimeSpan Timeout => timeout ?? UpstreamRequestPolicy.Timeout(options.Value.RequestTimeoutSeconds);

    public DfResourceClient Resource() => new(handler, Timeout);

    public DfPersonalClient Personal(string importToken) => new(importToken, handler, Timeout);
}
