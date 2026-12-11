using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Lxns.Models;
using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.Lxns;

/// <summary>Checks an imported personal key against the player endpoint before it is stored.</summary>
public interface ILxnsKeyProbe
{
    Task<Player> VerifyAsync(string personalKey, CancellationToken cancellationToken = default);
}

public sealed class LxnsKeyProbe(IOptions<ProvidersOptions> options, UpstreamTransport transport = default)
    : ILxnsKeyProbe
{
    public async Task<Player> VerifyAsync(string personalKey, CancellationToken cancellationToken = default)
    {
        LxnsPersonalClient client = new(personalKey,
            transport.WithDefaultTimeout(UpstreamRequestPolicy.Timeout(options.Value.RequestTimeoutSeconds)));
        return await UpstreamRequestPolicy.ExecuteAsync(
            () => client.GetPlayerAsync(null!, cancellationToken), cancellationToken);
    }
}
