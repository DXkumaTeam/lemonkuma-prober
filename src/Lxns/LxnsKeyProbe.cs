using Lemonkuma.Prober.Lxns.Models;

namespace Lemonkuma.Prober.Lxns;

/// <summary>Checks an imported personal key against the player endpoint before it is stored.</summary>
public interface ILxnsKeyProbe
{
    Task<Player> VerifyAsync(string personalKey, CancellationToken cancellationToken = default);
}

public sealed class LxnsKeyProbe : ILxnsKeyProbe
{
    public async Task<Player> VerifyAsync(string personalKey, CancellationToken cancellationToken = default)
    {
        LxnsPersonalClient client = new(personalKey);
        return await client.GetPlayerAsync(null!, cancellationToken);
    }
}
