using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Lxns.Models;

namespace Lemonkuma.Prober.Lxns;

/// <summary>Lxns personal endpoints authenticated with an OAuth access token.</summary>
public class LxnsOAuthDataClient(string accessToken, UpstreamTransport transport = default)
    : LxnsDataClient("Authorization", $"Bearer {accessToken}", transport)
{
    public async Task<Player> GetPlayerAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<Player>("/api/v0/user/maimai/player", cancellationToken);

    public async Task<List<Record>> GetRecordsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<Record>>("/api/v0/user/maimai/player/scores", cancellationToken);

    public async Task UploadRecordsAsync(IEnumerable<Record> records,
        CancellationToken cancellationToken = default) =>
        await PostAsync("/api/v0/user/maimai/player/scores", new { scores = records }, cancellationToken);
}
